using System.IO;
using System.Windows;
using DocViewer.Core;
using DocViewer.Core.Online;
using Microsoft.Web.WebView2.Core;

namespace DocViewer;

public partial class AccountLoginWindow : Window
{
    private readonly WebLoginSite _site;
    private readonly string _profileDir;
    private readonly List<string> _visitedOrigins = new();
    private bool _closing;

    public IReadOnlyList<StoredCookie> CapturedCookies { get; private set; } = Array.Empty<StoredCookie>();

    public AccountLoginWindow(WebLoginSite site)
    {
        _site = site;
        InitializeComponent();
        Title = "账号登录";
        HintText.Text = $"请在下方打开的{site.DisplayName}官方页面完成登录。登录完成后点击“完成登录”；" +
                        "本应用不会接触你的账号密码，也不会代你购买或订阅。";
        StatusText.Text = "正在打开官方页面…";
        _profileDir = Path.Combine(AppPaths.Root, "login-webview", Guid.NewGuid().ToString("N"));
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_profileDir);
            var environment = await CoreWebView2Environment.CreateAsync(null, _profileDir);
            await Browser.EnsureCoreWebView2Async(environment);
            Browser.CoreWebView2.NavigationStarting += OnNavigationStarting;
            Browser.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
            Browser.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            Browser.Source = _site.HomeUrl;
        }
        catch
        {
            StatusText.Text = "登录页面暂时无法打开。系统可能缺少网页组件，请安装 Microsoft Edge WebView2 Runtime 后重试。";
            CancelButton.IsEnabled = true;
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !IsAllowedHost(uri.Host))
        {
            e.Cancel = true;
            StatusText.Text = "登录只允许访问对应书源的官方页面。";
            return;
        }

        string origin = uri.GetLeftPart(UriPartial.Authority);
        lock (_visitedOrigins)
        {
            if (!_visitedOrigins.Contains(origin)) _visitedOrigins.Add(origin);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && IsAllowedHost(uri.Host))
            Browser.Source = uri;
        else
            StatusText.Text = "登录只允许访问对应书源的官方页面。";
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            StatusText.Text = "官方页面加载失败，请检查网络后重试。";
            return;
        }
        DoneButton.IsEnabled = true;
        StatusText.Text = "请在页面上完成登录，登录成功后点击“完成登录”。";
    }

    private async void OnDone(object sender, RoutedEventArgs e)
    {
        if (Browser.CoreWebView2 == null || _closing) return;
        DoneButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        StatusText.Text = "正在读取登录状态…";
        try
        {
            var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string url in _site.CaptureUrls) urls.Add(url);
            lock (_visitedOrigins)
            {
                foreach (string origin in _visitedOrigins) urls.Add(origin + "/");
            }

            var cookies = new Dictionary<string, StoredCookie>(StringComparer.OrdinalIgnoreCase);
            foreach (string url in urls)
            {
                List<CoreWebView2Cookie> list;
                try
                {
                    list = await Browser.CoreWebView2.CookieManager.GetCookiesAsync(url);
                }
                catch
                {
                    continue;
                }
                foreach (var cookie in list)
                {
                    if (string.IsNullOrWhiteSpace(cookie.Name) || !IsAllowedCookieHost(cookie.Domain)) continue;
                    DateTimeOffset? expires = null;
                    if (!cookie.IsSession && cookie.Expires != DateTime.MinValue)
                    {
                        try
                        {
                            expires = new DateTimeOffset(cookie.Expires.Kind == DateTimeKind.Utc
                                ? cookie.Expires
                                : cookie.Expires.ToUniversalTime());
                        }
                        catch { expires = null; }
                    }
                    var stored = new StoredCookie
                    {
                        Name = cookie.Name,
                        Value = cookie.Value,
                        Domain = cookie.Domain,
                        Path = cookie.Path,
                        Secure = cookie.IsSecure,
                        HttpOnly = cookie.IsHttpOnly,
                        Expires = expires
                    };
                    string key = stored.Domain + "|" + stored.Path + "|" + stored.Name;
                    cookies[key] = stored;
                }
            }

            CapturedCookies = cookies.Values.ToList();
            if (CapturedCookies.Count == 0)
            {
                StatusText.Text = "还没有检测到登录状态，请先在页面完成登录后再点击。";
                DoneButton.IsEnabled = true;
                CancelButton.IsEnabled = true;
                return;
            }
            _closing = true;
            DialogResult = true;
        }
        catch
        {
            StatusText.Text = "读取登录状态失败，请重试。";
            DoneButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        _closing = true;
        Close();
    }

    private bool IsAllowedHost(string host)
    {
        return _site.NavigationHosts.Any(suffix => HostMatches(host, suffix));
    }

    private bool IsAllowedCookieHost(string domain)
    {
        string host = domain.TrimStart('.');
        return _site.CookieHosts.Any(suffix => HostMatches(host, suffix));
    }

    private static bool HostMatches(string host, string suffix)
    {
        return host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try { Browser.Dispose(); } catch { }
        try
        {
            if (Directory.Exists(_profileDir)) Directory.Delete(_profileDir, recursive: true);
        }
        catch
        {
            // The temporary browser profile is best-effort cleanup after the window closes.
        }
    }
}
