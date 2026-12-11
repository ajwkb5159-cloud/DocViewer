using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocViewer.Core;
using DocViewer.Core.Online;
using DocViewer.Skins;
using Microsoft.Win32;

namespace DocViewer;

public partial class MainWindow : Window
{
    private readonly WordSkin _word = new();
    private readonly ExcelSkin _excel = new();
    private readonly PdfSkin _pdf = new();
    private IBookSkin _skin;

    private Book _book = FakeDoc.Create();
    private List<List<PageLine>> _pages = new();
    private int _chapter;
    private int _page;
    private double _zoom = 1.0;
    private double _fontScale = 1.0;
    private bool _autoZoom = true;
    private bool _ready;
    private int _wheelSum;
    private readonly AppState _state = AppState.Load();
    private ChapterWindow? _nav;
    private LibraryWindow? _library;
    private HelpWindow? _help;
    private string? _pendingOnline;
    private int _loadingChapter = -1;
    private int _pendingLoadPage = -1;
    private bool _pendingLastPage;
    private int _bookGeneration;
    private string _historyKey = "";
    private int _historyChapter = -1;
    private int _historyPage = -1;
    private string _historySkin = "";
    private ChapterPrefetcher? _prefetcher;
    private CancellationTokenSource? _onlineCts;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();

        WireSkin(_word);
        WireSkin(_excel);
        WireSkin(_pdf);

        _skin = _word;
        LoadState();
        SkinHost.Content = _skin;
        ApplyChrome();
        UpdateMenuChecks();

        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        PreviewKeyDown += OnKeyDown;
        PreviewMouseWheel += OnWheel;
        Drop += OnDrop;
        Closing += (_, _) =>
        {
            _closing = true;
            SaveState();
            StopOnlineSession();
            OnlineLibrary.Instance.Shutdown();
        };
    }

    private void WireSkin(IBookSkin skin)
    {
        skin.ZoomRequested += (_, z) => SetZoom(z, manual: true);
        skin.FontStepRequested += (_, d) =>
        {
            _fontScale = Math.Clamp(_fontScale + d * 0.05, 0.8, 1.6);
            Repaginate(render: true);
            SaveState();
        };
        skin.PageNavRequested += (_, nav) =>
        {
            switch (nav)
            {
                case PageNav.First: _page = 0; break;
                case PageNav.Last: _page = _pages.Count - 1; break;
                case PageNav.Prev: PrevPage(); return;
                case PageNav.Next: NextPage(); return;
            }
            Render();
            SaveState();
        };
        skin.OpenRequested += (_, _) => OpenBook();
        skin.NavRequested += (_, _) => ShowNavigation();
        skin.HelpRequested += (_, _) => ShowHelp();
    }

    private void LoadState()
    {
        _chapter = Math.Max(0, _state.Chapter);
        _page = Math.Max(0, _state.Page);
        _zoom = _state.Zoom is > 0.2 and < 3 ? _state.Zoom : 1.0;
        _autoZoom = _state.AutoZoom;
        Topmost = _state.Topmost;

        string skinName = (Cli.Skin ?? _state.Skin ?? "word").ToLowerInvariant();
        _skin = skinName switch
        {
            "excel" => _excel,
            "pdf" => _pdf,
            _ => _word
        };

        string? path = Cli.Book;
        if (string.IsNullOrWhiteSpace(path)) path = _state.BookPath;

        if (!string.IsNullOrWhiteSpace(Cli.Online))
        {
            OpenOnlineOrRemember(Cli.Online!);
        }
        else if (string.IsNullOrWhiteSpace(Cli.Book) &&
                 !string.IsNullOrWhiteSpace(_state.OnlineSourceId) &&
                 !string.IsNullOrWhiteSpace(_state.OnlineBookId))
        {
            OpenOnlineOrRemember(_state.OnlineSourceId + ":" + _state.OnlineBookId);
        }
        else if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try
            {
                _book = BookLoader.Load(path);
            }
            catch
            {
                _book = FakeDoc.Create();
                _chapter = 0;
                _page = 0;
            }
        }
        else
        {
            _chapter = 0;
            _page = 0;
        }

        // 在线书还没拉回目录前，_book 是占位文档，不能用它把记忆章节夹成 0。
        if (string.IsNullOrWhiteSpace(_pendingOnline))
            _chapter = Math.Clamp(_chapter, 0, Math.Max(0, _book.Chapters.Count - 1));
    }

    private void OpenOnlineOrRemember(string spec)
    {
        var parsed = ParseOnlineSpec(spec);
        if (parsed == null)
        {
            _pendingOnline = spec;
            _book = FakeDoc.Create();
            _chapter = 0;
            _page = 0;
            return;
        }

        _pendingOnline = spec;
        _book = FakeDoc.Create();

        // 只有当前状态记录的就是这本书时才沿用章节/页码，否则从头开始。
        if (!string.Equals(_state.OnlineSourceId, parsed.Value.Source, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_state.OnlineBookId, parsed.Value.Book, StringComparison.OrdinalIgnoreCase))
        {
            _chapter = 0;
            _page = 0;
        }
    }

    private static (string Source, string Book)? ParseOnlineSpec(string spec)
    {
        int colon = spec.IndexOf(':');
        if (colon <= 0 || colon >= spec.Length - 1) return null;
        string source = spec[..colon].Trim();
        string book = spec[(colon + 1)..].Trim();
        return source.Length > 0 && book.Length > 0 ? (source, book) : null;
    }

    private void ApplyChrome()
    {
        Title = _skin.FileName + _skin.WindowSuffix;
        try
        {
            Icon = BitmapFrame.Create(new Uri($"pack://application:,,,/Assets/{_skin.IconName}"));
        }
        catch
        {
            // 图标缺失不影响使用
        }
    }

    private void UpdateMenuChecks()
    {
        MenuWord.IsChecked = _skin.Kind == SkinKind.Word;
        MenuExcel.IsChecked = _skin.Kind == SkinKind.Excel;
        MenuPdf.IsChecked = _skin.Kind == SkinKind.Pdf;
        MenuTopmost.IsChecked = Topmost;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ready = true;
        if (_autoZoom || _skin.Kind == SkinKind.Excel) _zoom = _skin.FitZoom;

        if (!string.IsNullOrWhiteSpace(_pendingOnline))
        {
            string spec = _pendingOnline;
            _pendingOnline = null;
            await OpenOnlineSpecAsync(spec);
        }

        Repaginate(render: true);

        if (Cli.UiTest is { Length: > 0 } uiDir)
        {
            RunUiTest(uiDir);
            return;
        }

        if (Cli.Library) ShowLibrary();

        if (Cli.Shot is { Length: > 0 } shot)
            CaptureAndExit(shot);
        else if (Cli.SelfTest is { Length: > 0 } report)
            RunSelfTest(report);
        else if (Cli.OnlineTest is { Length: > 0 } onlineReport)
            RunOnlineTest(onlineReport);
    }

    private async Task OpenOnlineSpecAsync(string spec)
    {
        var parsed = ParseOnlineSpec(spec);
        if (parsed == null) return;

        try
        {
            var book = await OnlineLibrary.Instance.OpenBookAsync(parsed.Value.Source, parsed.Value.Book,
                CancellationToken.None);
            bool resume = true;
            AdoptOnlineBook(book, resume);
        }
        catch (Exception ex)
        {
            bool quiet = Cli.Shot != null || Cli.SelfTest != null || Cli.OnlineTest != null ||
                         Cli.UiTest != null;
            if (!quiet)
                MessageBox.Show(this, "无法打开在线书：\n" + ex.Message, "打开", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
        }
    }

    private async void RunOnlineTest(string reportPath)
    {
        await OnlineTestRunner.RunAsync(reportPath);
        Application.Current.Shutdown();
    }

    private async void RunUiTest(string directory)
    {
        var log = new List<string>();
        string testBook = Path.Combine(directory, "history-test.txt");
        string historyKey = "";
        try
        {
            Directory.CreateDirectory(directory);

            File.WriteAllText(testBook, BuildUiTestBook(), new UTF8Encoding(false));
            historyKey = HistoryStore.LocalKey(testBook);
            HistoryStore.Remove(historyKey);
            HistoryStore.Touch(new HistoryEntry
            {
                Key = historyKey,
                BookPath = testBook,
                BookName = "历史续读测试",
                Chapter = 2,
                ChapterTitle = "第3章 续读测试3",
                Page = 0,
                TotalChapters = 3,
                Skin = "word"
            });
            HistoryStore.Reload();

            ShowLibrary();
            await Task.Delay(900);
            if (_library == null) throw new InvalidOperationException("书库窗口未创建");

            await _library.SearchForTestAsync("斗罗");
            await Task.Delay(500);
            if (_library.ResultCountForTest == 0)
                throw new InvalidOperationException("书库搜索没有返回结果");
            CaptureWindow(_library, Path.Combine(directory, "library-search.png"));
            log.Add($"library-search {_library.ActualWidth:0}x{_library.ActualHeight:0} results={_library.ResultCountForTest}");

            _library.SelectShelfForTest();
            await Task.Delay(4500);
            CaptureWindow(_library, Path.Combine(directory, "library-shelf.png"));
            log.Add("library-shelf");

            _library.SelectHistoryForTest();
            await Task.Delay(600);
            CaptureWindow(_library, Path.Combine(directory, "library-history.png"));
            log.Add("library-history");

            bool opened = await _library.OpenFirstHistoryForTestAsync();
            await Task.Delay(800);
            if (!opened) throw new InvalidOperationException("历史列表没有可续读条目");
            if (_chapter != 2)
                throw new InvalidOperationException($"历史续读章节不正确：{_chapter + 1}，预期 3");
            log.Add($"history resume -> chapter {_chapter + 1} book={_book.Name}");
            CaptureWindow(this, Path.Combine(directory, "main-history.png"));

            ShowHelp();
            await Task.Delay(700);
            if (_help == null) throw new InvalidOperationException("帮助窗口未创建");
            string helpText = CollectText(_help);
            foreach (string bad in new[] { ".txt", ".json", ".epub", ".exe", "cookie", "sidecar", "state.", "sources." })
            {
                if (helpText.Contains(bad, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"帮助窗口仍含技术名词：{bad}");
            }
            if (!helpText.Contains("F1"))
                throw new InvalidOperationException("帮助窗口缺少 F1 说明");
            CaptureWindow(_help, Path.Combine(directory, "help.png"));
            log.Add($"help {_help.ActualWidth:0}x{_help.ActualHeight:0}");
            _help.Close();

            await TestHelpButtonsAsync(log, directory);
            await TestExcelZoomAsync(log, directory);

            var editor = new SourceEditorWindow { Owner = this, Icon = Icon };
            editor.Show();
            await Task.Delay(900);
            CaptureWindow(editor, Path.Combine(directory, "source-editor.png"));
            log.Add($"source-editor {editor.ActualWidth:0}x{editor.ActualHeight:0}");
            editor.Close();

            log.Add("UITEST OK");
        }
        catch (Exception ex)
        {
            log.Add("UITEST FAILED: " + ex);
        }
        finally
        {
            try
            {
                if (historyKey.Length > 0)
                {
                    HistoryStore.Remove(historyKey);
                    HistoryStore.Reload();
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                if (File.Exists(testBook)) File.Delete(testBook);
            }
            catch
            {
                // ignore
            }

            try
            {
                _help?.Close();
                _library?.Close();
            }
            catch
            {
                // ignore
            }

            try
            {
                File.WriteAllLines(Path.Combine(directory, "uitest.log"), log);
            }
            catch
            {
                // 报告写不进去不影响退出
            }
            Application.Current.Shutdown();
        }
    }

    private static string BuildUiTestBook()
    {
        var builder = new StringBuilder();
        for (int chapter = 1; chapter <= 3; chapter++)
        {
            builder.AppendLine($"第{chapter}章 续读测试{chapter}");
            for (int line = 1; line <= 8; line++)
                builder.AppendLine($"这是第{chapter}章的第{line}段测试正文，用于验证历史记录续读和分页排版。");
        }
        return builder.ToString();
    }

    private async Task TestHelpButtonsAsync(List<string> log, string directory)
    {
        foreach (var kind in new[] { SkinKind.Word, SkinKind.Excel, SkinKind.Pdf })
        {
            SwitchSkin(kind);
            await Task.Delay(300);
            SkinHost.UpdateLayout();

            if (kind == SkinKind.Pdf)
            {
                var text = FindDescendant<TextBlock>(_skin as DependencyObject,
                    t => (t.Text ?? "") == "帮助");
                if (text == null)
                    throw new InvalidOperationException("PDF 帮助入口未找到");

                var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent
                };
                text.RaiseEvent(args);
            }
            else
            {
                var tab = FindDescendant<ToggleButton>(_skin as DependencyObject,
                    t => (t.Content as string) == "帮助");
                if (tab == null)
                    throw new InvalidOperationException($"{kind} 帮助标签未找到");
                tab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }

            await Task.Delay(500);
            if (_help == null)
                throw new InvalidOperationException($"{kind} 帮助按钮没有打开说明窗口");
            log.Add($"help button {kind}: OK");

            if (kind == SkinKind.Word)
                CaptureWindow(_help, Path.Combine(directory, "help.png"));

            _help.Close();
            await Task.Delay(200);
        }

        SwitchSkin(SkinKind.Word);
    }

    private async Task TestExcelZoomAsync(List<string> log, string directory)
    {
        SwitchSkin(SkinKind.Excel);
        await Task.Delay(300);

        double height100 = _excel.CreateConfig(_fontScale, 1.0).Height;
        double height150 = _excel.CreateConfig(_fontScale, 1.5).Height;
        if (height150 >= height100)
            throw new InvalidOperationException(
                $"Excel 缩放后可用高度没有变化：{height100:0} -> {height150:0}");

        SetZoom(1.5, manual: true);
        await Task.Delay(350);
        SkinHost.UpdateLayout();

        if (Math.Abs(_excel.ViewZoom - 1.5) > 0.001)
            throw new InvalidOperationException($"Excel 缩放值不正确：{_excel.ViewZoom:0.00}");

        var zoomText = FindDescendant<TextBlock>(_excel, t => t.Name == "ZoomText");
        if (zoomText == null || zoomText.Text != "150%")
            throw new InvalidOperationException($"Excel 状态栏缩放显示不正确：{zoomText?.Text ?? "(null)"}");

        CaptureWindow(this, Path.Combine(directory, "excel-zoom.png"));
        log.Add($"excel zoom 150% ok height={height100:0}->{height150:0} pages={_pages.Count}");

        SetZoom(1.0, manual: true);
        await Task.Delay(200);
        SwitchSkin(SkinKind.Word);
    }

    private static string CollectText(DependencyObject? root)
    {
        var text = new StringBuilder();
        if (root == null) return text.ToString();

        void Visit(DependencyObject node)
        {
            if (node is TextBlock block) text.AppendLine(block.Text);
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                Visit(VisualTreeHelper.GetChild(node, i));
        }

        Visit(root);
        return text.ToString();
    }

    private static T? FindDescendant<T>(DependencyObject? root, Func<T, bool> predicate)
        where T : DependencyObject
    {
        if (root == null) return null;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && predicate(match)) return match;

            var found = FindDescendant(child, predicate);
            if (found != null) return found;
        }
        return null;
    }

    private static void CaptureWindow(Window window, string path)
    {
        window.UpdateLayout();
        int width = (int)Math.Ceiling(window.ActualWidth > 100 ? window.ActualWidth : window.Width);
        int height = (int)Math.Ceiling(window.ActualHeight > 100 ? window.ActualHeight : window.Height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private async void RunSelfTest(string reportPath)
    {
        var log = new List<string>();
        try
        {
            await WaitForCurrentChapterAsync(12000);
            log.Add($"book={_book.Name} chapters={_book.Chapters.Count} chars={_book.CharCount}");
            log.Add($"start skin={_skin.Kind} title={Title} pages={_pages.Count} page={_page + 1}");

            NextPage();
            log.Add($"next -> page {_page + 1}/{_pages.Count} chapter {_chapter + 1}");
            NextPage();
            log.Add($"next -> page {_page + 1}/{_pages.Count} chapter {_chapter + 1}");
            PrevPage();
            log.Add($"prev -> page {_page + 1}/{_pages.Count} chapter {_chapter + 1}");

            foreach (var kind in new[] { SkinKind.Excel, SkinKind.Pdf, SkinKind.Word })
            {
                SwitchSkin(kind);
                await Task.Delay(350);
                log.Add($"switch -> {_skin.Kind} title={Title} pages={_pages.Count} page={_page + 1}");
            }

            GoChapter(5);
            await Task.Delay(350);
            log.Add($"gochapter 6 -> chapter {_chapter + 1} title={_book.Chapters[_chapter].Title} pages={_pages.Count}");

            if (_book.IsOnline && _book.Chapters.Count > 8)
            {
                await WaitForCurrentChapterAsync(15000);
                await WaitForPrefetchWindowAsync(5, 20000);
                int loaded = Enumerable.Range(2, 6).Count(i => _book.Chapters[i].IsLoaded);
                log.Add($"prefetch around 6 -> {loaded}/6 loaded");
                if (loaded < 2)
                    throw new InvalidOperationException("在线预取窗口没有生效");
            }

            _fontScale = 1.1;
            Repaginate(render: true);
            log.Add($"font 1.1 -> pages={_pages.Count}");

            SwitchSkin(SkinKind.Excel);
            await Task.Delay(350);
            CheckExcelLayout(log);

            double excel100 = _excel.CreateConfig(_fontScale, 1.0).Height;
            double excel150 = _excel.CreateConfig(_fontScale, 1.5).Height;
            if (excel150 >= excel100)
                throw new InvalidOperationException(
                    $"Excel 缩放分页高度未变化：{excel100:0} -> {excel150:0}");
            log.Add($"excel zoom capacity 100%={excel100:0} 150%={excel150:0}");

            log.Add("SELFTEST OK");
        }
        catch (Exception ex)
        {
            log.Add("SELFTEST FAILED: " + ex);
        }

        string? dir = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllLines(reportPath, log);
        Application.Current.Shutdown();
    }

    private void CheckExcelLayout(List<string> log)
    {
        var chapter = _book.Chapters[_chapter];
        var config = _excel.CreateConfig(_fontScale, _zoom);
        var pages = Paginator.Paginate(chapter.Paragraphs, config);

        double maxUsed = 0;
        foreach (var page in pages)
        {
            double used = page.Sum(line => line.RowHeight);
            maxUsed = Math.Max(maxUsed, used);
            if (used > config.Height + 0.5)
                throw new InvalidOperationException(
                    $"Excel 分页溢出：{used:0.0} > {config.Height:0.0}");
        }

        string source = string.Concat(chapter.Paragraphs
            .Where(p => !string.IsNullOrWhiteSpace(p.Text))
            .Select(p => p.Text));
        string laidOut = string.Concat(pages.SelectMany(p => p)
            .Select(line => line.Text.Replace("（续）", "")));
        if (source != laidOut)
            throw new InvalidOperationException("Excel 分页丢字");

        log.Add($"excel layout pages={pages.Count} max={maxUsed:0.0}/{config.Height:0.0} chars={laidOut.Length}");
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_ready) return;
        if (_autoZoom)
        {
            double fit = _skin.FitZoom;
            if (Math.Abs(fit - _zoom) > 0.004) _zoom = fit;
        }
        if (_skin.Kind == SkinKind.Excel)
            Repaginate(render: true);
        else
            Render();
    }

    private void Repaginate(bool render)
    {
        if (!_ready) return;
        var chapter = _book.Chapters[_chapter];

        if (_book.IsOnline && !chapter.IsLoaded)
        {
            _pages = new List<List<PageLine>> { new() };
            _page = 0;
            if (render)
            {
                bool error = !string.IsNullOrWhiteSpace(chapter.LoadError);
                string message = error
                    ? "本章暂时无法加载\n\n" + chapter.LoadError
                    : "正在加载文档…";
                RenderLoading(message, error);
            }
            if (string.IsNullOrWhiteSpace(chapter.LoadError))
                _ = EnsureOnlineChapterAsync(_chapter, _pendingLastPage);
            return;
        }

        var config = _skin.CreateConfig(_fontScale, _zoom);
        _pages = Paginator.Paginate(chapter.Paragraphs, config);
        if (_pages.Count == 0) _pages.Add(new List<PageLine>());

        if (_pendingLastPage)
        {
            _page = _pages.Count - 1;
            _pendingLastPage = false;
        }
        else if (_pendingLoadPage >= 0)
        {
            _page = Math.Clamp(_pendingLoadPage, 0, _pages.Count - 1);
            _pendingLoadPage = -1;
        }
        else
        {
            _page = Math.Clamp(_page, 0, _pages.Count - 1);
        }

        if (render) Render();
    }

    private void Render()
    {
        if (!_ready || _pages.Count == 0) return;
        var chapter = _book.Chapters[_chapter];
        int firstRow = 0;
        for (int i = 0; i < _page && i < _pages.Count; i++)
            firstRow += _pages[i].Count;

        _skin.Render(_pages[Math.Clamp(_page, 0, _pages.Count - 1)], new PageStatus
        {
            Page = _page + 1,
            Total = _pages.Count,
            Words = _book.CharCount,
            Zoom = _zoom,
            Chapter = chapter.Title,
            FirstRow = firstRow
        });
    }

    private void RenderLoading(string message, bool isError = false)
    {
        if (!_ready) return;
        var chapter = _book.Chapters[_chapter];
        _skin.Render(Array.Empty<PageLine>(), new PageStatus
        {
            Page = 1,
            Total = 1,
            Words = _book.CharCount,
            Zoom = _zoom,
            Chapter = chapter.Title,
            IsLoading = true,
            IsError = isError,
            LoadingText = WrapMessage(message)
        });
    }

    private static string WrapMessage(string message, int width = 26)
    {
        var output = new List<string>();
        foreach (string raw in message.Split('\n'))
        {
            string line = raw.TrimEnd();
            while (line.Length > width)
            {
                output.Add(line[..width]);
                line = line[width..];
            }
            output.Add(line);
        }
        return string.Join("\n", output).Trim();
    }

    private async Task EnsureOnlineChapterAsync(int index, bool toLast)
    {
        if (!_book.IsOnline || index < 0 || index >= _book.Chapters.Count) return;
        if (_loadingChapter == index) return;

        var chapter = _book.Chapters[index];
        if (chapter.IsLoaded)
        {
            if (_chapter == index) UpdatePrefetchWindow();
            return;
        }

        _loadingChapter = index;
        int generation = _bookGeneration;
        var book = _book;
        var prefetcher = _prefetcher;
        bool paused = false;

        try
        {
            OnlineChapterResult result;
            var inFlight = prefetcher?.GetInFlight(index);
            if (inFlight != null)
            {
                // 目标章正好在预取：复用同一个请求，避免取消后重新拉一次
                try
                {
                    result = _onlineCts is { } cts
                        ? await inFlight.WaitAsync(cts.Token)
                        : await inFlight;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            else
            {
                if (prefetcher != null)
                {
                    await prefetcher.PauseAsync();
                    paused = true;
                }

                if (chapter.IsLoaded)
                {
                    if (_chapter == index)
                    {
                        _pendingLastPage = toLast;
                        Repaginate(render: true);
                        UpdatePrefetchWindow();
                        SaveState();
                    }
                    return;
                }

                // 暂停/换书期间可能已经切走了，别再为旧书发起新请求
                if (generation != _bookGeneration || !ReferenceEquals(book, _book) || _closing) return;

                result = await OnlineLibrary.Instance.FetchChapterAsync(
                    book, index, _onlineCts?.Token ?? CancellationToken.None);
            }

            if (generation != _bookGeneration || !ReferenceEquals(book, _book) || _closing) return;

            if (result.Ok)
            {
                chapter.Paragraphs = result.Paragraphs;
                chapter.IsLoaded = true;
                chapter.LoadError = "";
                chapter.IsUnavailable = false;
                book.Recount();

                if (_chapter == index)
                {
                    _pendingLastPage = toLast;
                    Repaginate(render: true);
                    UpdatePrefetchWindow();
                }
                SaveState();
            }
            else
            {
                if (_onlineCts?.IsCancellationRequested == true || _closing) return;
                chapter.LoadError = result.Error;
                chapter.IsUnavailable = result.IsUnavailable;
                if (_chapter == index)
                    RenderLoading("本章暂时无法加载\n\n" + result.Error, isError: true);
            }
        }
        catch (OperationCanceledException)
        {
            // 关闭/换书/前台暂停取消：不写错误，也不覆盖已有正文
        }
        finally
        {
            if (paused) prefetcher?.Resume();
            if (_loadingChapter == index) _loadingChapter = -1;
        }
    }

    private void RetryCurrentChapter()
    {
        if (!_book.IsOnline) return;
        var chapter = _book.Chapters[_chapter];
        chapter.IsLoaded = false;
        chapter.Paragraphs.Clear();
        chapter.LoadError = "";
        chapter.IsUnavailable = false;
        _pendingLoadPage = _page;
        Repaginate(render: true);
        SaveState();
    }

    private void NextPage()
    {
        var chapter = _book.Chapters[_chapter];
        if (_book.IsOnline && !chapter.IsLoaded)
        {
            _ = EnsureOnlineChapterAsync(_chapter, false);
            return;
        }

        if (_page + 1 < _pages.Count)
        {
            _page++;
        }
        else if (_chapter + 1 < _book.Chapters.Count)
        {
            _chapter++;
            _page = 0;
            UpdatePrefetchWindow();
            Repaginate(render: true);
            SaveState();
            return;
        }
        else
        {
            return;
        }
        Render();
        SaveState();
    }

    private void PrevPage()
    {
        var chapter = _book.Chapters[_chapter];
        if (_book.IsOnline && !chapter.IsLoaded)
        {
            _ = EnsureOnlineChapterAsync(_chapter, false);
            return;
        }

        if (_page > 0)
        {
            _page--;
        }
        else if (_chapter > 0)
        {
            _chapter--;
            _page = 0;
            UpdatePrefetchWindow();
            if (_book.IsOnline && !_book.Chapters[_chapter].IsLoaded)
            {
                _pendingLastPage = true;
                Repaginate(render: true);
                SaveState();
                return;
            }
            Repaginate(render: false);
            _page = _pages.Count - 1;
        }
        else
        {
            return;
        }
        Render();
        SaveState();
    }

    private void GoChapter(int index)
    {
        if (index < 0 || index >= _book.Chapters.Count) return;
        _chapter = index;
        _page = 0;
        _pendingLoadPage = -1;
        _pendingLastPage = false;
        UpdatePrefetchWindow();
        Repaginate(render: true);
        SaveState();
    }

    private void SetZoom(double value, bool manual)
    {
        _zoom = Math.Clamp(value, 0.4, 2.5);
        if (manual) _autoZoom = false;
        // Excel 一屏能放下的行数会随缩放变化，必须重新分页；Word / PDF 是固定页面，重绘即可。
        if (_skin.Kind == SkinKind.Excel)
            Repaginate(render: true);
        else
            Render();
        SaveState();
    }

    private void OpenBook()
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开",
            Filter = "文档 (*.txt;*.epub)|*.txt;*.epub|文本文件 (*.txt)|*.txt|电子书 (*.epub)|*.epub|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
            LoadBook(dialog.FileName);
    }

    private void LoadBook(string path)
    {
        try
        {
            StopOnlineSession();
            _pendingOnline = null;
            _book = BookLoader.Load(path);
            _bookGeneration++;
            _chapter = 0;
            _page = 0;
            _pendingLoadPage = -1;
            _pendingLastPage = false;
            _state.BookPath = path;
            Repaginate(render: true);
            SaveState();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开该文件：\n" + ex.Message, "打开", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void StopOnlineSession()
    {
        _bookGeneration++;
        _loadingChapter = -1;
        _pendingLastPage = false;
        _pendingLoadPage = -1;

        _prefetcher?.Dispose();
        _prefetcher = null;

        _onlineCts?.Cancel();
        _onlineCts?.Dispose();
        _onlineCts = null;

        // 换书/关软件：取消排队与进行中的请求，并清空已经缓存在内存里的正文
        ChapterPrefetcher.ClearLoadedChapters(_book);
    }

    private void StartOnlineSession(Book book)
    {
        _onlineCts?.Cancel();
        _onlineCts?.Dispose();
        _onlineCts = new CancellationTokenSource();

        int interval = SourceStore.Find(book.SourceId)?.RequestIntervalMs ?? 1200;
        _prefetcher = new ChapterPrefetcher(book,
            (b, index, ct) => OnlineLibrary.Instance.FetchChapterAsync(b, index, ct),
            Math.Max(200, interval));
    }

    private void UpdatePrefetchWindow()
    {
        if (!_book.IsOnline || _prefetcher == null) return;
        if (_chapter < 0 || _chapter >= _book.Chapters.Count) return;
        if (!_book.Chapters[_chapter].IsLoaded) return;
        _prefetcher.UpdateWindow(_chapter);
    }

    private void AdoptOnlineBook(Book book, bool resume, int chapter = -1, int page = -1)
    {
        StopOnlineSession();
        _book = book;
        _bookGeneration++;

        if (chapter < 0)
        {
            chapter = resume ? book.StartChapter : 0;
            page = resume ? book.StartPage : 0;
            if (resume &&
                string.Equals(_state.OnlineSourceId, book.SourceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_state.OnlineBookId, book.RemoteId, StringComparison.OrdinalIgnoreCase))
            {
                chapter = Math.Max(0, _state.Chapter);
                page = Math.Max(0, _state.Page);
            }
        }

        _chapter = Math.Clamp(chapter, 0, Math.Max(0, book.Chapters.Count - 1));
        _page = 0;
        _pendingLoadPage = Math.Max(0, page);
        _pendingLastPage = false;
        _loadingChapter = -1;

        StartOnlineSession(book);
        Repaginate(render: true);
        UpdatePrefetchWindow();
        SaveState();
    }

    private void ShowLibrary()
    {
        if (_library is { IsVisible: true })
        {
            _library.Activate();
            return;
        }

        _library = new LibraryWindow { Owner = this, Icon = Icon };
        _library.BookReady += (_, e) =>
        {
            _library?.Close();
            AdoptOnlineBook(e.Book, e.Resume, e.Chapter, e.Page);
        };
        _library.LocalBookReady += (_, e) =>
        {
            _library?.Close();
            OpenLocalHistory(e.Path, e.Chapter, e.Page);
        };
        _library.Closed += (_, _) => _library = null;
        _library.Show();
    }

    private void OpenLocalHistory(string path, int chapter, int page)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show(this, "这本本地文档已经不在原位置了：\n" + path, "打开",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        LoadBook(path);
        if (!string.Equals(_book.Path, path, StringComparison.OrdinalIgnoreCase)) return;

        _chapter = Math.Clamp(chapter, 0, Math.Max(0, _book.Chapters.Count - 1));
        _page = Math.Max(0, page);
        _pendingLoadPage = -1;
        _pendingLastPage = false;
        Repaginate(render: true);
        SaveState();
    }

    private void ShowHelp()
    {
        if (_help is { IsVisible: true })
        {
            _help.Activate();
            return;
        }

        _help = new HelpWindow(_skin) { Owner = this, Icon = Icon };
        _help.Closed += (_, _) => _help = null;
        _help.Show();
    }

    private async Task WaitForCurrentChapterAsync(int timeoutMs)
    {
        int start = Environment.TickCount;
        while (_ready && _book.IsOnline)
        {
            var chapter = _book.Chapters[_chapter];
            if (chapter.IsLoaded || !string.IsNullOrWhiteSpace(chapter.LoadError)) break;
            if (Environment.TickCount - start >= timeoutMs) break;
            await Task.Delay(120);
        }
    }

    private async Task WaitForPrefetchWindowAsync(int center, int timeoutMs)
    {
        int start = Environment.TickCount;
        while (Environment.TickCount - start < timeoutMs)
        {
            int loaded = 0;
            int from = Math.Max(0, center - 3);
            int to = Math.Min(_book.Chapters.Count - 1, center + 3);
            for (int i = from; i <= to; i++)
            {
                if (i != center && _book.Chapters[i].IsLoaded) loaded++;
            }
            if (loaded >= 4) return;
            await Task.Delay(150);
        }
    }

    private void ShowNavigation()
    {
        if (_nav is { IsVisible: true })
        {
            _nav.Activate();
            return;
        }
        _nav = new ChapterWindow(_book, _chapter) { Owner = this, Icon = Icon };
        _nav.ChapterSelected += (_, index) =>
        {
            GoChapter(index);
            _nav?.Close();
        };
        _nav.Show();
    }

    private void SaveState()
    {
        if (_book.IsOnline)
        {
            _state.BookPath = "";
            _state.OnlineSourceId = _book.SourceId;
            _state.OnlineBookId = _book.RemoteId;
            _state.OnlineName = _book.Name;
        }
        else
        {
            _state.BookPath = _book.Path;
            _state.OnlineSourceId = null;
            _state.OnlineBookId = null;
            _state.OnlineName = null;
        }

        _state.Chapter = _chapter;
        _state.Page = _page;
        _state.Skin = _skin.Kind.ToString().ToLowerInvariant();
        _state.Zoom = _zoom;
        _state.AutoZoom = _autoZoom;
        _state.Topmost = Topmost;
        _state.Save();
        UpdateHistory();
    }

    private void UpdateHistory(bool force = false)
    {
        if (!_book.IsOnline && string.IsNullOrWhiteSpace(_book.Path)) return;

        string key = _book.IsOnline
            ? HistoryStore.OnlineKey(_book.SourceId, _book.RemoteId)
            : HistoryStore.LocalKey(_book.Path);
        string skin = _skin.Kind.ToString().ToLowerInvariant();

        if (!force && key == _historyKey && _chapter == _historyChapter &&
            _page == _historyPage && skin == _historySkin)
            return;

        string chapterTitle = _chapter >= 0 && _chapter < _book.Chapters.Count
            ? _book.Chapters[_chapter].Title
            : "";

        HistoryStore.Touch(new HistoryEntry
        {
            Key = key,
            SourceId = _book.SourceId,
            BookId = _book.RemoteId,
            BookPath = _book.Path,
            BookName = _book.Name,
            Author = _book.Author,
            Chapter = _chapter,
            ChapterTitle = chapterTitle,
            Page = _page,
            TotalChapters = _book.Chapters.Count,
            Skin = skin,
            UpdatedAt = DateTimeOffset.Now
        });

        _historyKey = key;
        _historyChapter = _chapter;
        _historyPage = _page;
        _historySkin = skin;
    }

    private void SwitchSkin(SkinKind kind)
    {
        IBookSkin next = kind switch
        {
            SkinKind.Excel => _excel,
            SkinKind.Pdf => _pdf,
            _ => _word
        };
        if (ReferenceEquals(next, _skin)) return;

        _skin = next;
        SaveState();
        SkinHost.Content = _skin;
        SkinHost.UpdateLayout();
        ApplyChrome();
        UpdateMenuChecks();

        if (_autoZoom || kind == SkinKind.Excel) _zoom = _skin.FitZoom;
        Repaginate(render: true);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1)
        {
            ShowHelp();
            e.Handled = true;
            return;
        }

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (!ctrl)
        {
            switch (e.Key)
            {
                case Key.PageDown:
                case Key.Right:
                case Key.Down:
                    NextPage();
                    e.Handled = true;
                    return;
                case Key.PageUp:
                case Key.Left:
                case Key.Up:
                    PrevPage();
                    e.Handled = true;
                    return;
                case Key.Home:
                    _page = 0;
                    Render();
                    e.Handled = true;
                    return;
                case Key.End:
                    _page = _pages.Count - 1;
                    Render();
                    e.Handled = true;
                    return;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.O:
                OpenBook();
                break;
            case Key.F:
                ShowNavigation();
                break;
            case Key.L:
                ShowLibrary();
                break;
            case Key.R:
                RetryCurrentChapter();
                break;
            case Key.D1:
            case Key.NumPad1:
                SwitchSkin(SkinKind.Word);
                break;
            case Key.D2:
            case Key.NumPad2:
                SwitchSkin(SkinKind.Excel);
                break;
            case Key.D3:
            case Key.NumPad3:
                SwitchSkin(SkinKind.Pdf);
                break;
            case Key.D0:
            case Key.NumPad0:
                _autoZoom = true;
                SetZoom(_skin.FitZoom, manual: false);
                break;
            case Key.OemPlus:
            case Key.Add:
                SetZoom(_zoom + 0.1, manual: true);
                break;
            case Key.OemMinus:
            case Key.Subtract:
                SetZoom(_zoom - 0.1, manual: true);
                break;
        }
        e.Handled = true;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            SetZoom(_zoom + (e.Delta > 0 ? 0.1 : -0.1), manual: true);
            e.Handled = true;
            return;
        }
        _wheelSum += e.Delta;
        if (Math.Abs(_wheelSum) >= 120)
        {
            if (_wheelSum > 0) PrevPage(); else NextPage();
            _wheelSum = 0;
        }
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        string ext = Path.GetExtension(files[0]).ToLowerInvariant();
        if (ext is ".txt" or ".epub" or ".md")
        {
            LoadBook(files[0]);
            e.Handled = true;
        }
    }

    private void OnMenuOpen(object sender, RoutedEventArgs e) => OpenBook();

    private void OnMenuLibrary(object sender, RoutedEventArgs e) => ShowLibrary();

    private void OnMenuRetry(object sender, RoutedEventArgs e) => RetryCurrentChapter();

    private void OnMenuNav(object sender, RoutedEventArgs e) => ShowNavigation();

    private void OnMenuHelp(object sender, RoutedEventArgs e) => ShowHelp();

    private void OnMenuSkin(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string tag) return;
        SwitchSkin(tag switch
        {
            "excel" => SkinKind.Excel,
            "pdf" => SkinKind.Pdf,
            _ => SkinKind.Word
        });
        UpdateMenuChecks();
    }

    private void OnMenuTopmost(object sender, RoutedEventArgs e)
    {
        Topmost = MenuTopmost.IsChecked;
        SaveState();
    }

    private void OnMenuExit(object sender, RoutedEventArgs e) => Close();

    private async void CaptureAndExit(string path)
    {
        await WaitForCurrentChapterAsync(12000);
        await Task.Delay(900);
        UpdateLayout();

        int width = (int)Math.Ceiling(ActualWidth);
        int height = (int)Math.Ceiling(ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(this);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await using (var stream = File.Create(path))
            encoder.Save(stream);

        Application.Current.Shutdown();
    }
}
