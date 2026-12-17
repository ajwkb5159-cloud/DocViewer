using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using DocViewer.Core.Online;

namespace DocViewer;

public partial class SourceEditorWindow : Window
{
    private sealed class SourceItem
    {
        public SourceDefinition Definition { get; init; } = new();
        public string Display { get; init; } = "";
        public string Subtitle { get; init; } = "";
    }

    private sealed class Field : INotifyPropertyChanged
    {
        private string _value = "";

        public string Key { get; init; } = "";
        public string Label { get; init; } = "";
        public bool IsReadOnly { get; init; }
        public bool IsMultiline { get; init; }

        public string Value
        {
            get => _value;
            set
            {
                if (_value == value) return;
                _value = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly ObservableCollection<Field> _fields = new();
    private SourceDefinition _current = new();
    private readonly CancellationTokenSource _lifetime = new();

    public SourceEditorWindow()
    {
        InitializeComponent();
        FieldGrid.ItemsSource = _fields;
        Loaded += (_, _) => LoadSources();
        OnlineLibrary.Instance.Accounts.Changed += RefreshAccount;
        Closed += (_, _) =>
        {
            OnlineLibrary.Instance.Accounts.Changed -= RefreshAccount;
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    private void LoadSources(string? selectId = null)
    {
        var items = SourceStore.All.Select(s => new SourceItem
        {
            Definition = s,
            Display = s.Name,
            Subtitle = s.IsBuiltin ? "内置书源" : "自定义书源"
        }).ToList();
        SourceList.ItemsSource = items;

        int index = 0;
        if (selectId != null)
        {
            int found = items.FindIndex(i => i.Definition.Id.Equals(selectId, StringComparison.OrdinalIgnoreCase));
            if (found >= 0) index = found;
        }
        if (items.Count > 0) SourceList.SelectedIndex = index;
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SourceList.SelectedItem is not SourceItem item) return;
        _current = item.Definition.Clone();
        FormTitle.Text = _current.Name;
        FormHint.Text = _current.IsBuiltin
            ? "公开章节可直接阅读，会员权限按书源单独确认"
            : "URL 支持 {keyword} {page} {bookId} {chapterId} 占位符";
        BuildFields(_current);
        RefreshAccount(_current.Id);
    }

    private void RefreshAccount(string id)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(() => RefreshAccount(id)); return; }
        if (_current.Id != id || _lifetime.IsCancellationRequested) return;
        AccountPanel.Visibility = _current.IsBuiltin ? Visibility.Visible : Visibility.Collapsed;
        var provider = OnlineLibrary.Instance.Accounts.Find(id);
        var state = provider?.State ?? LoginState.Pending;
        LoginLabel.Text = state switch
        {
            LoginState.SignedIn => "已登录",
            LoginState.Expired => "登录已失效",
            LoginState.SignedOut => "未登录",
            _ => "登录待接入"
        };
        bool full = provider?.SupportsFullText == true && state != LoginState.Pending;
        FullTextLabel.Text = full ? "会员全文 · 按章确认" : "会员全文 · 待接入";
        AccountNote.Text = state == LoginState.Pending
            ? $"{_current.Name}尚未确认支持本应用登录。可阅读公开的完整章节，遇到试读时保留进度。"
            : full ? "仅阅读已获授权的完整章节，不会自动购买或订阅。" : "登录状态与章节阅读权限分别确认。";
        LoginButton.Content = state == LoginState.SignedIn ? "退出登录" :
            state == LoginState.Expired ? "重新登录" : "登录";
        LoginButton.IsEnabled = state != LoginState.Pending && _current.Enabled;
        LoginButton.ToolTip = AccountNote.Text;
    }

    private async void OnAccountAction(object sender, RoutedEventArgs e)
    {
        var provider = OnlineLibrary.Instance.Accounts.Find(_current.Id);
        if (provider == null || provider.State == LoginState.Pending || !_current.Enabled) return;
        LoginButton.IsEnabled = false;
        SourceList.IsEnabled = false;
        try
        {
            if (provider.State == LoginState.SignedIn) await provider.LogoutAsync(_lifetime.Token);
            else await provider.LoginAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { AppendLog("账号操作未完成，请稍后重试。"); }
        finally
        {
            SourceList.IsEnabled = true;
            RefreshAccount(_current.Id);
        }
    }

    private void BuildFields(SourceDefinition def)
    {
        _fields.Clear();

        if (def.IsBuiltin)
        {
            Add("enabled", "启用（true/false）", def.Enabled ? "true" : "false");
            Add("interval", "请求间隔（毫秒）", def.RequestIntervalMs.ToString());
            if (def.Id.Equals("fanqie", StringComparison.OrdinalIgnoreCase))
                Add("sidecar", "使用本地 sidecar（true/false）", def.UseSidecar ? "true" : "false");
            return;
        }

        Add("name", "书源名称", def.Name);
        Add("enabled", "启用（true/false）", def.Enabled ? "true" : "false");
        Add("cookie", "Cookie（可选）", def.Cookie, multiline: true);
        Add("interval", "请求间隔（毫秒）", def.RequestIntervalMs.ToString());
        Add("headers", "请求头 JSON", JsonSerializer.Serialize(def.Headers, OnlineJson.Options), multiline: true);
        Add("encoding", "默认编码（auto/gbk/utf-8）", def.Encoding);

        Add("search.url", "搜索 URL", def.Search.Url);
        Add("search.method", "搜索方法（GET/POST）", def.Search.Method);
        Add("search.format", "搜索格式（json/html）", def.Search.Format);
        Add("search.list", "搜索列表路径", def.Search.ListPath);
        Add("search.id", "书名 ID 字段", def.Search.IdField);
        Add("search.title", "书名字段", def.Search.TitleField);
        Add("search.author", "作者字段", def.Search.AuthorField);
        Add("search.intro", "简介字段", def.Search.IntroField);
        Add("search.words", "字数字段", def.Search.WordsField);
        Add("search.regex", "搜索正则（命名分组 id/title/author）", def.Search.Regex, multiline: true);

        Add("catalog.url", "目录 URL", def.Catalog.Url);
        Add("catalog.method", "目录方法（GET/POST）", def.Catalog.Method);
        Add("catalog.format", "目录格式（json/html）", def.Catalog.Format);
        Add("catalog.list", "目录列表路径", def.Catalog.ListPath);
        Add("catalog.id", "章节 ID 字段", def.Catalog.IdField);
        Add("catalog.title", "章节标题字段", def.Catalog.TitleField);
        Add("catalog.words", "章节字数字段", def.Catalog.WordsField);
        Add("catalog.regex", "目录正则（命名分组 id/title）", def.Catalog.Regex, multiline: true);

        Add("content.url", "正文 URL", def.Content.Url);
        Add("content.method", "正文方法（GET/POST）", def.Content.Method);
        Add("content.format", "正文格式（json/html）", def.Content.Format);
        Add("content.path", "正文 JSON 路径", def.Content.ContentPath);
        Add("content.regex", "正文正则（命名分组 content）", def.Content.Regex, multiline: true);
        Add("content.body", "POST 请求体模板", def.Content.Body, multiline: true);
        Add("content.encoding", "正文编码（可空）", def.Content.Encoding);
    }

    private void Add(string key, string label, string value, bool multiline = false)
    {
        _fields.Add(new Field { Key = key, Label = label, Value = value ?? "", IsMultiline = multiline });
    }

    private string V(string key) =>
        _fields.FirstOrDefault(f => f.Key == key)?.Value?.Trim() ?? "";

    private void ReadForm(SourceDefinition def)
    {
        def.Enabled = ParseBool(V("enabled"), def.Enabled);
        if (!def.IsBuiltin) def.Cookie = V("cookie");
        else def.Cookie = "";
        def.RequestIntervalMs = Math.Clamp(ParseInt(V("interval"), def.RequestIntervalMs), 200, 60000);

        if (def.IsBuiltin)
        {
            if (def.Id.Equals("fanqie", StringComparison.OrdinalIgnoreCase))
                def.UseSidecar = ParseBool(V("sidecar"), def.UseSidecar);
            return;
        }

        string name = V("name");
        if (name.Length > 0) def.Name = name;
        def.Encoding = V("encoding") is { Length: > 0 } encoding ? encoding : "auto";

        string headers = V("headers");
        if (headers.Length > 0)
        {
            try
            {
                def.Headers = JsonSerializer.Deserialize<Dictionary<string, string>>(headers) ?? new();
            }
            catch
            {
                throw new FormatException("请求头 JSON 格式错误");
            }
        }
        else
        {
            def.Headers = new Dictionary<string, string>();
        }

        ReadEndpoint(def.Search, "search");
        ReadEndpoint(def.Catalog, "catalog");
        ReadEndpoint(def.Content, "content");
        def.Content.Body = V("content.body");
    }

    private void ReadEndpoint(EndpointSpec spec, string prefix)
    {
        spec.Url = V(prefix + ".url");
        string method = V(prefix + ".method").ToUpperInvariant();
        spec.Method = method == "POST" ? "POST" : "GET";
        string format = V(prefix + ".format").ToLowerInvariant();
        spec.Format = format == "html" ? "html" : "json";
        spec.ListPath = V(prefix + ".list");
        spec.Regex = V(prefix + ".regex");
        spec.Encoding = V(prefix + ".encoding");
    }

    private void ReadSearchFields(EndpointSpec spec)
    {
        spec.IdField = V("search.id");
        spec.TitleField = V("search.title");
        spec.AuthorField = V("search.author");
        spec.IntroField = V("search.intro");
        spec.WordsField = V("search.words");
    }

    private void ReadCatalogFields(EndpointSpec spec)
    {
        spec.IdField = V("catalog.id");
        spec.TitleField = V("catalog.title");
        spec.WordsField = V("catalog.words");
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        try
        {
            var def = _current.Clone();
            ReadForm(def);
            if (!def.IsBuiltin)
            {
                if (string.IsNullOrWhiteSpace(def.Name))
                    throw new FormatException("书源名称不能为空");
                if (string.IsNullOrWhiteSpace(def.Search.Url) ||
                    string.IsNullOrWhiteSpace(def.Catalog.Url) ||
                    string.IsNullOrWhiteSpace(def.Content.Url))
                    throw new FormatException("搜索 / 目录 / 正文三个 URL 都要填写");
                ReadSearchFields(def.Search);
                ReadCatalogFields(def.Catalog);
                def.Content.ContentPath = V("content.path");
            }

            SourceStore.Update(def);
            OnlineLibrary.Instance.ReloadSources(def.Id);
            LoadSources(def.Id);
            AppendLog($"已保存：{def.Name}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存书源", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnNew(object sender, RoutedEventArgs e)
    {
        var def = SourceStore.CreateCustom();
        SourceStore.Update(def);
        OnlineLibrary.Instance.ReloadSources(def.Id);
        LoadSources(def.Id);
        AppendLog("已新建书源，填好接口后点保存");
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_current.IsBuiltin)
        {
            MessageBox.Show(this, "内置书源不能删除，只能禁用。", "删除书源",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var result = MessageBox.Show(this, $"确定删除书源「{_current.Name}」吗？", "删除书源",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (result != MessageBoxResult.OK) return;

        SourceStore.Remove(_current.Id);
        OnlineLibrary.Instance.ReloadSources(_current.Id);
        LoadSources();
        AppendLog("书源已删除");
    }

    private async void OnTestSearch(object sender, RoutedEventArgs e)
    {
        try
        {
            var source = BuildTempSource();
            AppendLog($"搜索「{TestKeyword.Text.Trim()}」…");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var results = await source.SearchAsync(TestKeyword.Text.Trim(), 1, cts.Token);
            AppendLog($"返回 {results.Count} 本");
            foreach (var book in results.Take(5))
                AppendLog($"  {book.Name} / {book.Author} / {book.BookId}");
        }
        catch (Exception ex)
        {
            AppendLog("搜索失败：" + ex.Message);
        }
    }

    private async void OnTestCatalog(object sender, RoutedEventArgs e)
    {
        string bookId = TestBookId.Text.Trim();
        if (bookId.Length == 0)
        {
            AppendLog("请先填书号");
            return;
        }

        try
        {
            var source = BuildTempSource();
            AppendLog($"拉取目录 {bookId} …");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var chapters = await source.GetCatalogAsync(bookId, cts.Token);
            AppendLog($"返回 {chapters.Count} 章");
            foreach (var chapter in chapters.Take(5))
                AppendLog($"  #{chapter.Index} {chapter.Title} ({chapter.Id})");
            if (TestChapterId.Text.Trim().Length == 0 && chapters.Count > 0)
                TestChapterId.Text = (chapters.FirstOrDefault(x => !x.IsVip) ?? chapters[0]).Id;
        }
        catch (Exception ex)
        {
            AppendLog("目录失败：" + ex.Message);
        }
    }

    private async void OnTestContent(object sender, RoutedEventArgs e)
    {
        string bookId = TestBookId.Text.Trim();
        string chapterId = TestChapterId.Text.Trim();
        if (bookId.Length == 0)
        {
            AppendLog("请先填书号");
            return;
        }

        try
        {
            var source = BuildTempSource();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            var chapters = await source.GetCatalogAsync(bookId, cts.Token);
            var chapter = chapterId.Length == 0
                ? chapters.FirstOrDefault(x => !x.IsVip) ?? chapters.FirstOrDefault()
                : chapters.FirstOrDefault(x => x.Id == chapterId);
            if (chapter == null) throw new InvalidOperationException("目录中没有对应章节");

            AppendLog($"下载正文 {bookId}/{chapter.Id} …");
            string text = await OnlineLibrary.Instance.ReadCheckedAsync(source, bookId, chapter, cts.Token);
            AppendLog($"已验证完整正文，共 {text.Length} 字");
        }
        catch (Exception ex)
        {
            AppendLog("正文失败：" + ex.Message);
        }
    }

    private IOnlineSource BuildTempSource()
    {
        var def = _current.Clone();
        ReadForm(def);
        return def.Id.ToLowerInvariant() switch
        {
            "qimao" => new QimaoSource(def),
            "fanqie" => new FanqieSource(def),
            "zongheng" => new ZonghengSource(def),
            "qidian" => new QidianSource(def),
            _ => new CustomSource(def)
        };
    }

    private void AppendLog(string message)
    {
        TestLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        TestLog.ScrollToEnd();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private static bool ParseBool(string text, bool fallback)
    {
        return bool.TryParse(text, out bool value) ? value : fallback;
    }

    private static int ParseInt(string text, int fallback)
    {
        return int.TryParse(text, out int value) ? value : fallback;
    }
}
