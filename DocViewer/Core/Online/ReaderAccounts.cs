using System.Net;

namespace DocViewer.Core.Online;

public enum ChapterAccess
{
    Complete, Trial, Incomplete, SignInRequired, Denied, PendingIntegration, TemporaryFailure
}

public sealed class ChapterAccessException(ChapterAccess status) : InvalidOperationException(
    ChapterChecks.Message(status))
{
    public ChapterAccess Status { get; } = status;
}

public enum LoginState { Pending, SignedOut, SignedIn, Expired }

/// <summary>Only register a provider with official desktop reader support. No purchase operation.</summary>
public interface IReaderAccount
{
    string SourceId { get; }
    LoginState State { get; }
    bool SupportsFullText { get; }
    event Action? Changed;
    Task LoginAsync(CancellationToken ct);
    Task LogoutAsync(CancellationToken ct);
    Task<ChapterAccess> CheckAccessAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct);
    Task<string> ReadEntitledChapterAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct);
}

/// <summary>A built-in source that can read a chapter using the user's official web session.</summary>
public interface ISessionChapterSource
{
    Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, ReaderSession session,
        CancellationToken ct);
}

public sealed class StoredCookie
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Path { get; set; } = "/";
    public bool Secure { get; set; }
    public bool HttpOnly { get; set; }
    public DateTimeOffset? Expires { get; set; }
}

/// <summary>Official login cookies kept in memory only; persistence is encrypted by WebSessionStore.</summary>
public sealed class ReaderSession
{
    private readonly CookieContainer _cookies = new();
    private readonly object _cookieGate = new();
    private int _usable;

    public IReadOnlyList<StoredCookie> Cookies { get; }

    public ReaderSession(IEnumerable<StoredCookie> cookies)
    {
        Cookies = cookies.Where(c => !string.IsNullOrWhiteSpace(c.Name) && !string.IsNullOrWhiteSpace(c.Domain))
            .ToList();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var stored in Cookies)
        {
            if (stored.Expires is { } expires && expires <= now) continue;
            try
            {
                var cookie = new Cookie(stored.Name, stored.Value,
                    string.IsNullOrWhiteSpace(stored.Path) ? "/" : stored.Path, stored.Domain)
                {
                    Secure = stored.Secure,
                    HttpOnly = stored.HttpOnly
                };
                if (stored.Expires is { } expiry) cookie.Expires = expiry.UtcDateTime;
                _cookies.Add(cookie);
                _usable++;
            }
            catch
            {
                // Ignore malformed cookies from an edited or rotated browser session.
            }
        }
    }

    public bool IsEmpty => _usable == 0;

    public bool IsExpired(DateTimeOffset now)
    {
        return _usable == 0 ||
               Cookies.All(c => c.Expires is { } expires && expires <= now);
    }

    public string CookieHeader(Uri uri)
    {
        try
        {
            lock (_cookieGate) return _cookies.GetCookieHeader(uri);
        }
        catch
        {
            return "";
        }
    }
}

/// <summary>Providers own their credentials. Neither source settings nor reading history represent a login.</summary>
public sealed class ReaderAccounts
{
    private readonly Dictionary<string, IReaderAccount> _providers = new(StringComparer.OrdinalIgnoreCase);
    public event Action<string>? Changed;
    public IReaderAccount? Find(string id) => _providers.GetValueOrDefault(id);

    public void Register(IReaderAccount provider)
    {
        if (string.IsNullOrWhiteSpace(provider.SourceId))
            throw new InvalidOperationException("账号提供方缺少书源标识");
        string id = provider.SourceId;
        if (_providers.TryGetValue(id, out var existing) && ReferenceEquals(existing, provider))
            return;
        _providers[id] = provider;
        provider.Changed += () => Changed?.Invoke(id);
    }

    public async Task<string> ReadAsync(string sourceId, string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        var provider = Find(sourceId);
        if (provider == null || !provider.SupportsFullText || provider.State == LoginState.Pending)
            throw new ChapterAccessException(ChapterAccess.PendingIntegration);
        if (provider.State != LoginState.SignedIn)
            throw new ChapterAccessException(ChapterAccess.SignInRequired);
        var access = await provider.CheckAccessAsync(bookId, chapter, ct);
        ct.ThrowIfCancellationRequested();
        if (access != ChapterAccess.Complete) throw new ChapterAccessException(access);
        if (provider.State != LoginState.SignedIn)
            throw new ChapterAccessException(ChapterAccess.SignInRequired);
        return await provider.ReadEntitledChapterAsync(bookId, chapter, ct);
    }
}

internal static class ChapterChecks
{
    public static string Message(ChapterAccess status) => status switch
    {
        ChapterAccess.Trial => "本章仅提供试读，已保留阅读位置",
        ChapterAccess.Incomplete => "正文可能不完整，未计入阅读进度",
        ChapterAccess.SignInRequired => "请在“管理书源”中登录后重试",
        ChapterAccess.Denied => "当前账号无权阅读本章，未发起订阅",
        ChapterAccess.PendingIntegration => "该书源的会员全文待接入，已保留阅读位置",
        _ => "本章暂时无法加载，按 Ctrl+R 重试"
    };

    // Inspect unfiltered text. ToParagraphs drops continuation instructions as non-body lines.
    internal static void Verify(string raw, int words)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new ChapterAccessException(ChapterAccess.Incomplete);
        var body = raw.AsSpan().Trim();
        if (body.EndsWith("需要订阅才可以继续阅读") || body.EndsWith("试读结束") ||
            body.EndsWith("本章为试读章节") || body.Contains("开通会员阅读全文", StringComparison.Ordinal))
            throw new ChapterAccessException(ChapterAccess.Trial);
        var tail = body[Math.Max(0, body.Length - 160)..];
        if (tail.Contains("请点击下一页", StringComparison.Ordinal) ||
            tail.Contains("本章未完", StringComparison.Ordinal) ||
            tail.Contains("本章尚未结束", StringComparison.Ordinal) ||
            body.EndsWith("点击加载更多") || body.IndexOf('\uFFFD') >= 0 ||
            (words >= 600 && body.Length < words * 0.6))
            throw new ChapterAccessException(ChapterAccess.Incomplete);
    }
}
