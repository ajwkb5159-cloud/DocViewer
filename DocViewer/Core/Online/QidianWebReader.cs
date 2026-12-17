using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DocViewer.Core.Online;

/// <summary>
/// 起点会员/已购章节的官方页面渲染兜底。只在公开 HTTP 正文拿不到可读内容时使用：
/// 用临时 WebView2 配置打开官方章节页，等待页面脚本完成正常渲染后读取可见正文，
/// 不解析站点加密脚本或字体映射，不调用购买接口，配置目录用后删除。
/// </summary>
internal sealed class QidianWebReader
{
    public static QidianWebReader Instance { get; } = new();

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Window? _host;
    private WebView2? _browser;
    private CoreWebView2? _core;
    private string? _profileDir;

    public async Task<string> ReadAsync(IReadOnlyList<string> urls, ReaderSession session, int expectedWords,
        CancellationToken ct)
    {
        if (urls.Count == 0) throw new InvalidOperationException("没有可用的起点章节地址");
        var app = Application.Current ?? throw new InvalidOperationException("无法打开起点官方页面");

        if (!app.Dispatcher.CheckAccess())
        {
            return await app.Dispatcher.InvokeAsync(() => ReadCoreAsync(urls, session, expectedWords, ct))
                .Task.Unwrap().ConfigureAwait(false);
        }
        return await ReadCoreAsync(urls, session, expectedWords, ct).ConfigureAwait(false);
    }

    private async Task<string> ReadCoreAsync(IReadOnlyList<string> urls, ReaderSession session,
        int expectedWords, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureReadyAsync(ct);
            var core = _core ?? throw new InvalidOperationException("起点官方页面未初始化");
            core.Stop();
            core.CookieManager.DeleteAllCookies();
            InjectCookies(core.CookieManager, session);

            Exception? last = null;
            foreach (string raw in urls.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !IsAllowedPage(uri)) continue;
                try
                {
                    string text = await NavigateAndReadAsync(core, uri, expectedWords, ct);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                    last = new InvalidOperationException("起点官方页面未返回正文");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (ChapterAccessException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }
            throw last ?? new InvalidOperationException("起点官方页面读取失败");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureReadyAsync(CancellationToken ct)
    {
        if (_host != null && _core != null) return;
        ct.ThrowIfCancellationRequested();

        _profileDir = Path.Combine(AppPaths.Root, "qidian-webview", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_profileDir);

        var browser = new WebView2();
        var host = new Window
        {
            Title = "DocViewer",
            Width = 2,
            Height = 2,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Opacity = 0.01,
            Content = browser
        };

        try
        {
            host.Show();
            var environment = await CoreWebView2Environment.CreateAsync(null, _profileDir);
            var controllerOptions = environment.CreateCoreWebView2ControllerOptions();
            controllerOptions.ProfileName = "qidian-render";
            controllerOptions.IsInPrivateModeEnabled = true;
            await browser.EnsureCoreWebView2Async(environment, controllerOptions);
            var core = browser.CoreWebView2 ?? throw new InvalidOperationException("网页组件初始化失败");

            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) =>
            {
                if (!IsAllowedUri(e.Uri)) e.Cancel = true;
            };

            _host = host;
            _browser = browser;
            _core = core;
        }
        catch
        {
            try { browser.Dispose(); } catch { }
            try { host.Close(); } catch { }
            try
            {
                if (Directory.Exists(_profileDir)) Directory.Delete(_profileDir, recursive: true);
            }
            catch
            {
                // 临时网页目录清不掉时留给下次或退出时再处理。
            }
            _profileDir = null;
            throw;
        }
    }

    private static void InjectCookies(CoreWebView2CookieManager manager, ReaderSession session)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var stored in session.Cookies)
        {
            if (string.IsNullOrWhiteSpace(stored.Name) || !IsAllowedCookieDomain(stored.Domain)) continue;
            if (stored.Expires is { } expiry && expiry <= now) continue;
            try
            {
                string path = string.IsNullOrWhiteSpace(stored.Path) ? "/" : stored.Path;
                var cookie = manager.CreateCookie(stored.Name, stored.Value, stored.Domain, path);
                cookie.IsSecure = stored.Secure;
                cookie.IsHttpOnly = stored.HttpOnly;
                if (stored.Expires is { } expires)
                    cookie.Expires = expires.UtcDateTime;
                manager.AddOrUpdateCookie(cookie);
            }
            catch
            {
                // 跳过格式异常的会话 Cookie，不影响其他登录态 Cookie。
            }
        }
    }

    private static async Task<string> NavigateAndReadAsync(CoreWebView2 core, Uri uri, int expectedWords,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var token = timeout.Token;

        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong navigationId = 0;
        void OnStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (navigationId == 0) navigationId = e.NavigationId;
        }
        void OnCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (navigationId != 0 && e.NavigationId == navigationId)
                completed.TrySetResult(e.IsSuccess);
        }

        core.Stop();
        core.NavigationStarting += OnStarting;
        core.NavigationCompleted += OnCompleted;
        try
        {
            core.Navigate(uri.AbsoluteUri);
            bool success;
            try
            {
                success = await completed.Task.WaitAsync(token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException("起点官方页面加载超时");
            }
            if (!success) throw new InvalidOperationException("起点官方页面加载失败");
        }
        finally
        {
            core.NavigationStarting -= OnStarting;
            core.NavigationCompleted -= OnCompleted;
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(25);
        DateTime lockedSince = DateTime.MinValue;
        string last = "";
        int stable = 0;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            var page = await ReadPageAsync(core);
            if (page.Text.Length == 0 && IsLoginPage(page))
                throw new ChapterAccessException(ChapterAccess.SignInRequired);
            if (page.Text.Length == 0 && IsErrorPage(page))
                throw new InvalidOperationException("起点官方页面返回错误或验证页");

            string text = page.Text;
            if (text.Length > 0)
            {
                if (text == last) stable++;
                else
                {
                    last = text;
                    stable = 0;
                    lockedSince = DateTime.MinValue;
                }
            }

            bool locked = QidianSource.HasPaywallText(last) || QidianSource.HasLoginText(last);
            double needed = expectedWords >= 600 ? expectedWords * 0.55 : 80;
            if (stable >= 2 && !locked && last.Length >= needed) return last;

            if (locked)
            {
                if (stable >= 2)
                {
                    if (lockedSince == DateTime.MinValue) lockedSince = DateTime.UtcNow;
                    if (DateTime.UtcNow - lockedSince >= TimeSpan.FromSeconds(5)) return last;
                }
            }

            try
            {
                await Task.Delay(300, token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException("起点官方页面加载超时");
            }
        }
        return last;
    }

    private readonly record struct PageSnapshot(string Text, string Title, string Url);

    private static async Task<PageSnapshot> ReadPageAsync(CoreWebView2 core)
    {
        const string script = """
(() => {
  const selectors = [
    '.read-content .content-wrap',
    '.read-content',
    '.content-text',
    '.chapter-content'
  ];
  let root = null;
  for (const selector of selectors) {
    const element = document.querySelector(selector);
    if (element) {
      root = element;
      break;
    }
  }
  let text = root ? (root.innerText || '') : '';
  if (!root) {
    const bodyText = document.body ? (document.body.innerText || '') : '';
    if (bodyText.trim().length <= 500) text = bodyText;
  }
  return {
    text: text,
    title: document.title || '',
    url: location.href || ''
  };
})()
""";
        try
        {
            string raw = await core.ExecuteScriptAsync(script);
            if (string.IsNullOrWhiteSpace(raw) || raw == "null") return new PageSnapshot("", "", "");
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                string? innerJson = root.GetString();
                if (string.IsNullOrWhiteSpace(innerJson)) return new PageSnapshot("", "", "");
                using var inner = JsonDocument.Parse(innerJson);
                return ParseSnapshot(inner.RootElement);
            }
            return ParseSnapshot(root);
        }
        catch
        {
            return new PageSnapshot("", "", "");
        }
    }

    private static PageSnapshot ParseSnapshot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return new PageSnapshot("", "", "");
        return new PageSnapshot(
            JsonPath.GetFirstString(root, "text"),
            JsonPath.GetFirstString(root, "title"),
            JsonPath.GetFirstString(root, "url"));
    }

    private static bool IsLoginPage(PageSnapshot page)
    {
        if (page.Title.Contains("登录", StringComparison.Ordinal) ||
            page.Title.Contains("登陆", StringComparison.Ordinal))
            return true;
        if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var uri)) return false;
        string host = uri.Host.ToLowerInvariant();
        return (host == "passport.yuewen.com" || host.StartsWith("passport.", StringComparison.Ordinal) ||
                host.StartsWith("login.", StringComparison.Ordinal)) && IsAllowedHost(host);
    }

    private static bool IsErrorPage(PageSnapshot page)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(page.Title,
                @"404\s*(?:页面|错误|Not\s*Found)|页面不存在|找不到页面|访问异常|安全验证|验证码|系统错误|出错了",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return true;
        return Uri.TryCreate(page.Url, UriKind.Absolute, out var uri) &&
               System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath, @"/404(?:[/.]|$)",
                   System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    public void Reset()
    {
        var app = Application.Current;
        if (app == null)
        {
            Cleanup();
            return;
        }

        if (app.Dispatcher.CheckAccess())
            _ = ResetCoreAsync();
        else
            app.Dispatcher.BeginInvoke(new Action(() => _ = ResetCoreAsync()));
    }

    private async Task ResetCoreAsync()
    {
        try
        {
            await _gate.WaitAsync();
            try
            {
                Cleanup();
            }
            finally
            {
                _gate.Release();
            }
        }
        catch
        {
            // 重置只做清理，不向 UI 抛出异常。
        }
    }

    public void Shutdown()
    {
        var app = Application.Current;
        if (app != null && !app.Dispatcher.CheckAccess())
        {
            try
            {
                app.Dispatcher.Invoke(Cleanup);
                return;
            }
            catch
            {
                return;
            }
        }
        Cleanup();
    }

    private void Cleanup()
    {
        try { _browser?.Dispose(); } catch { }
        try { _host?.Close(); } catch { }
        _browser = null;
        _core = null;
        _host = null;

        try
        {
            if (!string.IsNullOrEmpty(_profileDir) && Directory.Exists(_profileDir))
                Directory.Delete(_profileDir, recursive: true);
        }
        catch
        {
            // 临时目录删除失败不影响退出。
        }
        _profileDir = null;
    }

    private static bool IsAllowedPage(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps && IsAllowedHost(uri.Host);
    }

    private static bool IsAllowedUri(string raw)
    {
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) && IsAllowedPage(uri);
    }

    private static bool IsAllowedHost(string host)
    {
        return host.Equals("qidian.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".qidian.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("yuewen.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".yuewen.com", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAllowedCookieDomain(string domain)
    {
        string host = domain.TrimStart('.');
        return IsAllowedHost(host);
    }
}
