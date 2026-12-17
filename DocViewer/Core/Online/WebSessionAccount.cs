using System.Windows;
using DocViewer.Core;

namespace DocViewer.Core.Online;

public sealed class WebLoginSite
{
    public string SourceId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public Uri HomeUrl { get; init; } = new("https://example.com/");
    public string[] NavigationHosts { get; init; } = Array.Empty<string>();
    public string[] CookieHosts { get; init; } = Array.Empty<string>();
    public string[] CaptureUrls { get; init; } = Array.Empty<string>();
}

public static class WebLoginSites
{
    public static readonly WebLoginSite Qimao = new()
    {
        SourceId = "qimao",
        DisplayName = "七猫小说",
        HomeUrl = new Uri("https://www.qimao.com/"),
        NavigationHosts = new[] { "qimao.com", "wtzw.com" },
        CookieHosts = new[] { "qimao.com", "wtzw.com" },
        CaptureUrls = new[]
        {
            "https://www.qimao.com/",
            "https://xiaoshuo.wtzw.com/"
        }
    };

    public static readonly WebLoginSite Fanqie = new()
    {
        SourceId = "fanqie",
        DisplayName = "番茄小说",
        HomeUrl = new Uri("https://fanqienovel.com/"),
        NavigationHosts = new[]
        {
            "fanqienovel.com", "snssdk.com", "bytedance.com", "douyin.com", "toutiao.com"
        },
        CookieHosts = new[] { "fanqienovel.com" },
        CaptureUrls = new[]
        {
            "https://fanqienovel.com/",
            "https://www.fanqienovel.com/"
        }
    };

    public static readonly WebLoginSite Zongheng = new()
    {
        SourceId = "zongheng",
        DisplayName = "纵横小说",
        HomeUrl = new Uri("https://www.zongheng.com/"),
        NavigationHosts = new[] { "zongheng.com" },
        CookieHosts = new[] { "zongheng.com" },
        CaptureUrls = new[]
        {
            "https://www.zongheng.com/",
            "https://read.zongheng.com/"
        }
    };

    public static readonly WebLoginSite Qidian = new()
    {
        SourceId = "qidian",
        DisplayName = "起点中文网",
        HomeUrl = new Uri("https://www.qidian.com/"),
        NavigationHosts = new[]
        {
            "qidian.com", "yuewen.com", "ptlogin2.qq.com", "graph.qq.com",
            "open.weixin.qq.com", "wx.qq.com"
        },
        CookieHosts = new[] { "qidian.com", "yuewen.com" },
        CaptureUrls = new[]
        {
            "https://www.qidian.com/",
            "https://book.qidian.com/",
            "https://vipreader.qidian.com/",
            "https://m.qidian.com/",
            "https://passport.yuewen.com/"
        }
    };

    public static IReadOnlyList<WebLoginSite> All { get; } = new[] { Qimao, Fanqie, Zongheng, Qidian };
}

/// <summary>Official web-login account provider. The app never sees passwords or purchase endpoints.</summary>
public sealed class WebSessionAccount : IReaderAccount
{
    private readonly WebLoginSite _site;
    private readonly object _sync = new();
    private ReaderSession? _session;
    private CancellationTokenSource _sessionCts = new();
    private LoginState _state;

    public WebSessionAccount(WebLoginSite site)
    {
        _site = site;
        _session = WebSessionStore.Load(site.SourceId);
        _state = _session == null
            ? LoginState.SignedOut
            : _session.IsExpired(DateTimeOffset.UtcNow) ? LoginState.Expired : LoginState.SignedIn;
    }

    public string SourceId => _site.SourceId;
    public bool SupportsFullText => true;

    public LoginState State
    {
        get { lock (_sync) return _state; }
    }

    public event Action? Changed;

    public async Task LoginAsync(CancellationToken ct)
    {
        if (Application.Current is { } app && !app.Dispatcher.CheckAccess())
        {
            await app.Dispatcher.InvokeAsync(() => LoginAsync(ct)).Task.Unwrap().ConfigureAwait(false);
            return;
        }

        if (Application.Current == null) throw new InvalidOperationException("无法打开登录页面");
        var window = new AccountLoginWindow(_site);
        Window? owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ??
                        Application.Current.MainWindow;
        if (owner is { IsVisible: true }) window.Owner = owner;
        using var registration = ct.Register(() =>
        {
            if (window.Dispatcher.CheckAccess()) window.Close();
            else window.Dispatcher.BeginInvoke(() => window.Close());
        });

        bool? result = window.ShowDialog();
        if (result != true) throw new OperationCanceledException(ct);
        var session = new ReaderSession(window.CapturedCookies);
        if (session.IsEmpty) throw new InvalidOperationException("未检测到登录状态，请完成登录后重试");
        WebSessionStore.Save(SourceId, session);

        lock (_sync)
        {
            _session = session;
            _sessionCts.Dispose();
            _sessionCts = new CancellationTokenSource();
            _state = LoginState.SignedIn;
        }
        Changed?.Invoke();
    }

    public Task LogoutAsync(CancellationToken ct)
    {
        lock (_sync)
        {
            _session = null;
            _sessionCts.Cancel();
            _sessionCts.Dispose();
            _sessionCts = new CancellationTokenSource();
            _state = LoginState.SignedOut;
        }
        WebSessionStore.Delete(SourceId);
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    public Task<ChapterAccess> CheckAccessAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        lock (_sync)
        {
            if (_state != LoginState.SignedIn || _session == null) return Task.FromResult(ChapterAccess.SignInRequired);
            if (_session.IsExpired(DateTimeOffset.UtcNow)) return Task.FromResult(ChapterAccess.SignInRequired);
            return Task.FromResult(ChapterAccess.Complete);
        }
    }

    public async Task<string> ReadEntitledChapterAsync(string bookId, OnlineChapterInfo chapter,
        CancellationToken ct)
    {
        ReaderSession session;
        CancellationToken sessionToken;
        lock (_sync)
        {
            if (_state != LoginState.SignedIn || _session == null || _session.IsExpired(DateTimeOffset.UtcNow))
                throw new ChapterAccessException(ChapterAccess.SignInRequired);
            session = _session;
            sessionToken = _sessionCts.Token;
        }

        if (OnlineLibrary.Instance.GetSource(SourceId) is not ISessionChapterSource source)
            throw new ChapterAccessException(ChapterAccess.PendingIntegration);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, sessionToken);
        try
        {
            string text = await source.GetChapterTextAsync(bookId, chapter, session, linked.Token)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) throw new ChapterAccessException(ChapterAccess.Incomplete);
            return text;
        }
        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new ChapterAccessException(ChapterAccess.SignInRequired);
        }
    }
}

public static class WebAccounts
{
    public static void RegisterBuiltins(ReaderAccounts accounts)
    {
        foreach (var site in WebLoginSites.All)
        {
            if (accounts.Find(site.SourceId) != null) continue;
            accounts.Register(new WebSessionAccount(site));
        }
    }
}
