using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DocViewer.Core;
using DocViewer.Core.Online;

namespace DocViewer;

public sealed class OnlineBookEventArgs : EventArgs
{
    public OnlineBookEventArgs(Book book, bool resume, int chapter = 0, int page = 0)
    {
        Book = book;
        Resume = resume;
        Chapter = chapter;
        Page = page;
    }

    public Book Book { get; }
    public bool Resume { get; }
    public int Chapter { get; }
    public int Page { get; }
}

public sealed class LocalBookEventArgs : EventArgs
{
    public LocalBookEventArgs(string path, int chapter, int page)
    {
        Path = path;
        Chapter = chapter;
        Page = page;
    }

    public string Path { get; }
    public int Chapter { get; }
    public int Page { get; }
}

public partial class LibraryWindow : Window
{
    private enum Mode
    {
        Search,
        Shelf
    }

    private sealed class SourceItem
    {
        public SourceDefinition Definition { get; init; } = new();
        public string Display { get; init; } = "";
        public string Subtitle { get; init; } = "";
    }

    private sealed class ResultRow
    {
        public OnlineBookInfo Info { get; init; } = new();
        public string Name => Info.Name;
        public string Author => Info.Author.Length > 0 ? Info.Author : "—";
        public string WordsText => Info.WordCount > 0 ? $"{Info.WordCount:N0}" : "—";
        public string LastChapter => Info.LastChapter.Length > 0 ? Info.LastChapter : "—";
    }

    private sealed class HistoryRow
    {
        public HistoryRow(HistoryEntry entry)
        {
            Entry = entry;
            SourceName = entry.IsOnline
                ? SourceStore.Find(entry.SourceId)?.Name ?? entry.SourceId
                : "本地文档";
        }

        public HistoryEntry Entry { get; }
        public string Name => Entry.BookName;
        public string SourceName { get; }
        public string ProgressText => Entry.TotalChapters > 0
            ? $"第 {Entry.Chapter + 1}/{Entry.TotalChapters} 章 · 第 {Entry.Page + 1} 页"
            : $"第 {Entry.Chapter + 1} 章 · 第 {Entry.Page + 1} 页";
        public string UpdatedText => Entry.UpdatedAt.LocalDateTime.ToString("MM-dd HH:mm");
    }

    private CancellationTokenSource? _loadCts;
    private int _loadGeneration;
    private bool _busy;
    private bool _loaded;
    private bool _historyMode;
    private bool _syncingSelection;
    private bool _syncingMode;
    private Mode _mode = Mode.Search;
    private SourceItem? _source;
    private string _searchKeyword = "";
    private int _searchPage;
    private string _shelfSectionId = "";
    private int _shelfPage;
    private readonly List<ResultRow> _results = new();
    private readonly List<HistoryRow> _historyRows = new();
    private readonly Dictionary<string, IReadOnlyList<DiscoverSection>> _sectionsCache = new();

    private static readonly double[] ResultBaseWidths = { 290, 120, 90, 270 };
    private static readonly double[] ResultMinWidths = { 180, 80, 60, 150 };
    private static readonly double[] HistoryBaseWidths = { 270, 100, 230, 140 };
    private static readonly double[] HistoryMinWidths = { 170, 80, 180, 110 };

    public event EventHandler<OnlineBookEventArgs>? BookReady;
    public event EventHandler<LocalBookEventArgs>? LocalBookReady;

    public LibraryWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _loaded = true;
            RefreshSources();
            RefreshHistory();
            ScaleColumns();
            SearchBox.Focus();
        };
        SizeChanged += (_, _) => ScaleColumns();
        Activated += (_, _) =>
        {
            if (_loaded && !_busy) RefreshHistory();
        };
    }

    private void ScaleColumns()
    {
        if (!_loaded) return;
        ScaleColumns(ResultList, ResultBaseWidths, ResultMinWidths);
        ScaleColumns(HistoryResultList, HistoryBaseWidths, HistoryMinWidths);
    }

    private static void ScaleColumns(ListView list, double[] baseWidths, double[] minWidths)
    {
        if (list.Visibility != Visibility.Visible || list.ActualWidth < 200) return;
        if (list.View is not GridView view || view.Columns.Count != baseWidths.Length) return;

        double total = baseWidths.Sum();
        double available = list.ActualWidth - 26;
        double scale = Math.Clamp(available / total, 0.6, 2.2);
        for (int i = 0; i < baseWidths.Length; i++)
            view.Columns[i].Width = Math.Max(minWidths[i], Math.Floor(baseWidths[i] * scale));
    }

    private void RefreshSources()
    {
        string? selectedId = _source?.Definition.Id;
        var items = SourceStore.All
            .Select(s => new SourceItem
            {
                Definition = s,
                Display = s.Name,
                Subtitle = s.IsBuiltin ? "内置书源" : "自定义书源" + (s.Enabled ? "" : " · 已禁用")
            })
            .ToList();

        _syncingSelection = true;
        SourceList.ItemsSource = items;

        int index = 0;
        if (selectedId != null)
        {
            int found = items.FindIndex(i => i.Definition.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
            if (found >= 0) index = found;
        }
        if (items.Count > 0)
            SourceList.SelectedIndex = index;
        else
            SourceList.SelectedIndex = -1;
        _syncingSelection = false;

        if (SourceList.SelectedItem is SourceItem item)
        {
            _syncingSelection = true;
            HistoryNav.SelectedIndex = -1;
            _syncingSelection = false;
            _historyMode = false;
            ApplySource(item);
        }
    }

    private void RefreshHistory()
    {
        _historyRows.Clear();
        foreach (var entry in HistoryStore.All)
            _historyRows.Add(new HistoryRow(entry));

        HistoryHintText.Text = _historyRows.Count > 0
            ? $"{_historyRows.Count} 本 · 继续上次进度"
            : "还没有阅读记录";

        if (_historyMode)
        {
            HistoryResultList.ItemsSource = null;
            HistoryResultList.ItemsSource = _historyRows;
            ReadButton.IsEnabled = false;
            StatusText.Text = _historyRows.Count > 0
                ? $"共 {_historyRows.Count} 本历史记录"
                : "还没有阅读记录";
        }
    }

    private void OnHistoryNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        if (HistoryNav.SelectedIndex < 0) return;

        _syncingSelection = true;
        SourceList.SelectedIndex = -1;
        _syncingSelection = false;
        EnterHistoryMode();
    }

    private void EnterHistoryMode()
    {
        _loadGeneration++;
        _busy = false;
        _loadCts?.Cancel();

        _historyMode = true;
        RefreshHistory();
        ModeBar.Visibility = Visibility.Collapsed;
        ResultList.Visibility = Visibility.Collapsed;
        HistoryResultList.Visibility = Visibility.Visible;
        DetailPanel.Visibility = Visibility.Collapsed;
        Dispatcher.BeginInvoke(new Action(ScaleColumns), DispatcherPriority.Render);
        ReadButton.Content = "继续阅读";
        HintText.Text = "双击历史记录，从上次的章节和页码继续阅读。";
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        if (SourceList.SelectedItem is not SourceItem item) return;

        _syncingSelection = true;
        HistoryNav.SelectedIndex = -1;
        _syncingSelection = false;
        _historyMode = false;
        ApplySource(item);
    }

    private void ApplySource(SourceItem item)
    {
        _loadGeneration++;
        _busy = false;
        _loadCts?.Cancel();

        _source = item;
        _mode = Mode.Search;
        _searchKeyword = "";
        _searchPage = 0;
        _shelfSectionId = "";
        _shelfPage = 0;
        _results.Clear();
        BindResults();

        _syncingMode = true;
        ModeSearch.IsChecked = true;
        ModeShelf.IsChecked = false;
        ModeShelf.IsEnabled = item.Definition.Enabled &&
                              OnlineLibrary.Instance.SupportsDiscover(item.Definition.Id);
        _syncingMode = false;

        ModeBar.Visibility = Visibility.Visible;
        ResultList.Visibility = Visibility.Visible;
        HistoryResultList.Visibility = Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Collapsed;
        Dispatcher.BeginInvoke(new Action(ScaleColumns), DispatcherPriority.Render);
        ReadButton.Content = "开始阅读";
        ReadButton.IsEnabled = false;
        SectionCombo.Visibility = Visibility.Collapsed;
        SectionCombo.ItemsSource = null;
        MoreButton.Visibility = Visibility.Collapsed;
        SearchBox.IsEnabled = item.Definition.Enabled;

        if (!item.Definition.Enabled)
        {
            StatusText.Text = "该来源已禁用，可在书源管理中启用";
            HintText.Text = "启用书源后才能搜索和浏览。";
        }
        else
        {
            StatusText.Text = item.Definition.Name;
            HintText.Text = "输入书名或作者搜索；也可以切到「书库」浏览榜单。";
        }
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingMode || _historyMode) return;

        _loadGeneration++;
        _busy = false;
        _loadCts?.Cancel();

        _mode = ModeShelf.IsChecked == true ? Mode.Shelf : Mode.Search;
        SectionCombo.Visibility = _mode == Mode.Shelf ? Visibility.Visible : Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Collapsed;
        _results.Clear();
        BindResults();

        if (_mode == Mode.Shelf)
            _ = LoadSectionsAsync();
        else
        {
            StatusText.Text = "输入书名或作者搜索";
            MoreButton.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadSectionsAsync()
    {
        if (_source == null || !_source.Definition.Enabled) return;
        if (!OnlineLibrary.Instance.SupportsDiscover(_source.Definition.Id))
        {
            StatusText.Text = "该来源暂不支持书库浏览";
            _syncingMode = true;
            ModeShelf.IsEnabled = false;
            ModeSearch.IsChecked = true;
            _syncingMode = false;
            _mode = Mode.Search;
            SectionCombo.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            StatusText.Text = PageStatus.LoadingDots;
            string sourceId = _source.Definition.Id;
            var sections = await GetSectionsCachedAsync(sourceId, CancellationToken.None);
            if (_source == null || _source.Definition.Id != sourceId || _mode != Mode.Shelf) return;

            SectionCombo.ItemsSource = null;
            SectionCombo.ItemsSource = sections;
            SectionCombo.DisplayMemberPath = "Name";
            if (sections.Count == 0)
            {
                StatusText.Text = "该来源暂无书库栏目";
                return;
            }
            SectionCombo.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            StatusText.Text = "书库加载失败：" + Short(ex.Message);
        }
    }

    private async Task<IReadOnlyList<DiscoverSection>> GetSectionsCachedAsync(string sourceId,
        CancellationToken ct)
    {
        if (_sectionsCache.TryGetValue(sourceId, out var cached)) return cached;
        var sections = await OnlineLibrary.Instance.GetDiscoverSectionsAsync(sourceId, ct);
        _sectionsCache[sourceId] = sections;
        return sections;
    }

    private void OnSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _historyMode || _mode != Mode.Shelf) return;
        if (SectionCombo.SelectedItem is not DiscoverSection section) return;

        _shelfSectionId = section.Id;
        _shelfPage = 0;
        _loadGeneration++;
        _busy = false;
        _loadCts?.Cancel();
        _results.Clear();
        BindResults();
        _ = LoadShelfPageAsync(append: false, section);
    }

    private async Task LoadShelfPageAsync(bool append, DiscoverSection? section = null)
    {
        if (_busy || _source == null || _shelfSectionId.Length == 0) return;
        section ??= SectionCombo.SelectedItem as DiscoverSection;
        if (section == null) return;

        _busy = true;
        int generation = ++_loadGeneration;
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        int page = append ? _shelfPage + 1 : 1;
        string sourceId = _source.Definition.Id;
        string sectionId = _shelfSectionId;

        try
        {
            StatusText.Text = PageStatus.LoadingDots;
            var books = await OnlineLibrary.Instance.GetSectionBooksAsync(sourceId,
                sectionId, page, _loadCts.Token);

            if (generation != _loadGeneration) return;
            if (_source == null || _source.Definition.Id != sourceId ||
                _mode != Mode.Shelf || _shelfSectionId != sectionId) return;
            if (append) AppendResults(books); else ReplaceResults(books);
            _shelfPage = page;

            StatusText.Text = $"「{section.Name}」第 {page} 页 · {_results.Count} 本";
            HintText.Text = "双击结果开始阅读；正文按章实时获取，不下载、不落盘。";
            UpdateMoreButton();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = "书库加载失败：" + Short(ex.Message);
        }
        finally
        {
            if (generation == _loadGeneration) _busy = false;
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnSearch(sender, e);
            e.Handled = true;
        }
    }

    private async void OnSearch(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        if (_historyMode)
        {
            if (SourceList.Items.Count == 0) return;
            SourceList.SelectedIndex = 0;
        }

        if (_source == null)
        {
            StatusText.Text = "请先选择书源";
            return;
        }

        string keyword = SearchBox.Text.Trim();
        if (keyword.Length == 0)
        {
            StatusText.Text = "请输入书名或作者";
            return;
        }

        _searchKeyword = keyword;
        _searchPage = 0;
        _syncingMode = true;
        ModeSearch.IsChecked = true;
        ModeShelf.IsChecked = false;
        _syncingMode = false;
        _mode = Mode.Search;
        SectionCombo.Visibility = Visibility.Collapsed;
        _results.Clear();
        BindResults();

        await LoadSearchPageAsync(append: false);
    }

    private async Task LoadSearchPageAsync(bool append)
    {
        if (_busy || _source == null || _searchKeyword.Length == 0) return;

        _busy = true;
        int generation = ++_loadGeneration;
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        int page = append ? _searchPage + 1 : 1;
        string sourceId = _source.Definition.Id;
        string keyword = _searchKeyword;

        try
        {
            StatusText.Text = $"正在搜索「{keyword}」…";
            var books = await OnlineLibrary.Instance.SearchAsync(sourceId, keyword,
                page, _loadCts.Token);

            if (generation != _loadGeneration) return;
            if (_source == null || _source.Definition.Id != sourceId ||
                _mode != Mode.Search || _searchKeyword != keyword) return;
            if (append) AppendResults(books); else ReplaceResults(books);
            _searchPage = page;

            StatusText.Text = _results.Count > 0 ? $"找到 {_results.Count} 本" : "没有找到结果";
            HintText.Text = "双击结果开始阅读；正文按章实时获取，不下载、不落盘。";
            UpdateMoreButton();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = "搜索失败：" + Short(ex.Message);
        }
        finally
        {
            if (generation == _loadGeneration) _busy = false;
        }
    }

    private async void OnLoadMore(object sender, RoutedEventArgs e)
    {
        if (_historyMode) return;
        if (_mode == Mode.Shelf)
            await LoadShelfPageAsync(append: true);
        else
            await LoadSearchPageAsync(append: true);
    }

    private void ReplaceResults(IReadOnlyList<OnlineBookInfo> books)
    {
        _results.Clear();
        foreach (var book in books)
            _results.Add(new ResultRow { Info = book });
        BindResults();
    }

    private void AppendResults(IReadOnlyList<OnlineBookInfo> books)
    {
        var seen = _results
            .Select(r => r.Info.SourceId + "|" + r.Info.BookId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var book in books)
        {
            if (!seen.Add(book.SourceId + "|" + book.BookId)) continue;
            _results.Add(new ResultRow { Info = book });
        }
        BindResults();
    }

    private void BindResults()
    {
        ResultList.ItemsSource = null;
        ResultList.ItemsSource = _results;
        ReadButton.IsEnabled = false;
        DetailPanel.Visibility = Visibility.Collapsed;
    }

    private void UpdateMoreButton()
    {
        if (_historyMode || _results.Count == 0)
        {
            MoreButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (_mode == Mode.Search)
        {
            MoreButton.Visibility = Visibility.Visible;
            return;
        }

        MoreButton.Visibility = SectionCombo.SelectedItem is DiscoverSection { SupportsPaging: true }
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultList.SelectedItem is ResultRow) _ = OpenSelectedAsync();
    }

    private void OnHistoryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (HistoryResultList.SelectedItem is HistoryRow) _ = OpenSelectedHistoryAsync();
    }

    private void OnResultSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultList.SelectedItem is not ResultRow row)
        {
            ReadButton.IsEnabled = false;
            DetailPanel.Visibility = Visibility.Collapsed;
            return;
        }

        ReadButton.IsEnabled = true;
        string category = row.Info.Category;
        string intro = row.Info.Intro;
        string text = (category.Length > 0 ? "分类：" + category + "    " : "") +
                      (intro.Length > 0 ? "简介：" + intro : "");
        DetailText.Text = text.Trim();
        DetailPanel.Visibility = text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHistorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ReadButton.IsEnabled = HistoryResultList.SelectedItem is HistoryRow;
        DetailPanel.Visibility = Visibility.Collapsed;
    }

    private async void OnRead(object sender, RoutedEventArgs e)
    {
        if (_historyMode)
            await OpenSelectedHistoryAsync();
        else
            await OpenSelectedAsync();
    }

    private async Task OpenSelectedAsync()
    {
        if (_busy) return;
        if (ResultList.SelectedItem is not ResultRow row)
        {
            StatusText.Text = "请选择一本书";
            return;
        }

        _busy = true;
        StatusText.Text = "正在获取目录…";
        try
        {
            var book = await OnlineLibrary.Instance.OpenBookAsync(row.Info.SourceId, row.Info.BookId,
                CancellationToken.None, row.Info);
            BookReady?.Invoke(this, new OnlineBookEventArgs(book, resume: false));
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开失败：" + Short(ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task OpenSelectedHistoryAsync()
    {
        if (_busy) return;
        if (HistoryResultList.SelectedItem is not HistoryRow row)
        {
            StatusText.Text = "请选择一条历史记录";
            return;
        }

        var entry = row.Entry;
        if (entry.IsOnline)
        {
            var definition = SourceStore.Find(entry.SourceId);
            if (definition == null)
            {
                StatusText.Text = "该书源已不存在：" + entry.SourceId;
                return;
            }
            if (!definition.Enabled)
            {
                StatusText.Text = "该书源已禁用，可在书源管理中启用";
                return;
            }

            _busy = true;
            StatusText.Text = "正在获取目录…";
            try
            {
                var info = new OnlineBookInfo
                {
                    SourceId = entry.SourceId,
                    BookId = entry.BookId,
                    Name = entry.BookName,
                    Author = entry.Author,
                    LastChapter = entry.ChapterTitle
                };
                var book = await OnlineLibrary.Instance.OpenBookAsync(entry.SourceId, entry.BookId,
                    CancellationToken.None, info);
                BookReady?.Invoke(this,
                    new OnlineBookEventArgs(book, resume: true, entry.Chapter, entry.Page));
            }
            catch (Exception ex)
            {
                StatusText.Text = "打开失败：" + Short(ex.Message);
            }
            finally
            {
                _busy = false;
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(entry.BookPath) || !File.Exists(entry.BookPath))
        {
            StatusText.Text = "本地文档已不存在：" + entry.BookPath;
            return;
        }

        LocalBookReady?.Invoke(this, new LocalBookEventArgs(entry.BookPath, entry.Chapter, entry.Page));
    }

    private void OnManageSources(object sender, RoutedEventArgs e)
    {
        var editor = new SourceEditorWindow { Owner = this, Icon = Icon };
        editor.ShowDialog();
        _sectionsCache.Clear();
        RefreshSources();
        RefreshHistory();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    internal void SelectShelfForTest()
    {
        if (ModeShelf.IsEnabled) ModeShelf.IsChecked = true;
    }

    internal int ResultCountForTest => _results.Count;

    internal async Task SearchForTestAsync(string keyword)
    {
        SearchBox.Text = keyword;
        _searchKeyword = keyword;
        _searchPage = 0;
        _syncingMode = true;
        ModeSearch.IsChecked = true;
        ModeShelf.IsChecked = false;
        _syncingMode = false;
        _mode = Mode.Search;
        SectionCombo.Visibility = Visibility.Collapsed;
        _results.Clear();
        BindResults();
        await LoadSearchPageAsync(append: false);
    }

    internal void SelectHistoryForTest()
    {
        HistoryNav.SelectedIndex = 0;
    }

    internal async Task<bool> OpenFirstHistoryForTestAsync()
    {
        if (HistoryResultList.Items.Count == 0) return false;
        HistoryResultList.SelectedIndex = 0;
        await OpenSelectedHistoryAsync();
        return true;
    }

    private static string Short(string message)
    {
        message = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return message.Length > 180 ? message[..180] : message;
    }
}
