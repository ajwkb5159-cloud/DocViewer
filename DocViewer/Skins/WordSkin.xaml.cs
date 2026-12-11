using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using DocViewer.Core;

namespace DocViewer.Skins;

public partial class WordSkin : UserControl, IBookSkin
{
    public event EventHandler<double>? ZoomRequested;
    public event EventHandler<int>? FontStepRequested;
    public event EventHandler<PageNav>? PageNavRequested;
    public event EventHandler? OpenRequested;
    public event EventHandler? NavRequested;
    public event EventHandler? HelpRequested;

    private const double PageW = 794;
    private const double PageH = 1123;
    private const double MarginX = 120;
    private const double MarginY = 95;

    private double _zoom = 1;
    private bool _syncSlider;
    private readonly SolidColorBrush _headingBrush = new(Color.FromRgb(0x2F, 0x54, 0x96));
    private readonly SolidColorBrush _bodyBrush = new(Color.FromRgb(0x26, 0x26, 0x26));

    public WordSkin()
    {
        InitializeComponent();
        SizeChanged += (_, _) => RedrawRuler();
        Loaded += (_, _) => RedrawRuler();
    }

    public SkinKind Kind => SkinKind.Word;
    public string FileName => "2026年Q4部门工作总结.docx";
    public string WindowSuffix => " - Word";
    public string IconName => "word.ico";

    public double PageViewportHeight => Math.Max(200, PageScroll.ActualHeight - 34);
    public double FitZoom => Math.Clamp(PageViewportHeight / PageH, 0.4, 2.0);

    public PaginateConfig CreateConfig(double fontScale, double zoom) => new()
    {
        Width = PageW - MarginX * 2,
        Height = PageH - MarginY * 2,
        BodyFamily = "宋体",
        BodySize = 16 * fontScale,
        BodyLine = 27 * fontScale,
        HeadFamily = "微软雅黑",
        HeadSize = 21 * fontScale,
        HeadLine = 31 * fontScale,
        HeadSpaceBefore = 16 * fontScale,
        HeadSpaceAfter = 8 * fontScale
    };

    public void Render(IReadOnlyList<PageLine> lines, PageStatus status)
    {
        _zoom = status.Zoom;

        PageBorder.Width = PageW * _zoom;
        PageBorder.Height = PageH * _zoom;

        HeaderLeft.Text = System.IO.Path.GetFileNameWithoutExtension(FileName);
        HeaderLeft.Margin = new Thickness(MarginX * _zoom, 46 * _zoom, 0, 0);
        HeaderLeft.FontSize = 12 * _zoom;

        HeaderRight.Margin = new Thickness(0, 46 * _zoom, MarginX * _zoom, 0);
        HeaderRight.FontSize = 12 * _zoom;

        HeaderRule.Margin = new Thickness(MarginX * _zoom, 72 * _zoom, MarginX * _zoom, 0);

        PageNumberText.Margin = new Thickness(0, 0, 0, 40 * _zoom);
        PageNumberText.FontSize = 10 * _zoom;
        PageNumberText.Text = $"第 {status.Page} 页";

        LinesHost.Margin = new Thickness(MarginX * _zoom, MarginY * _zoom, MarginX * _zoom, MarginY * _zoom);

        if (status.IsLoading)
        {
            LinesHost.ItemsSource = new List<LineVM>
            {
                new()
                {
                    Text = string.IsNullOrWhiteSpace(status.LoadingText) ? "正在加载文档…" : status.LoadingText,
                    FontSize = 15 * _zoom,
                    LineHeight = 28 * _zoom,
                    FontFamily = new FontFamily("微软雅黑"),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
                    Margin = new Thickness(0, 160 * _zoom, 0, 0)
                }
            };
            PageStatusText.Text = status.IsError ? "加载失败" : "正在加载…";
            WordCountText.Text = $"{status.Words:N0} 个字";
            PageNumberText.Text = "";
            _syncSlider = true;
            ZoomSlider.Value = Math.Round(_zoom * 100);
            ZoomText.Text = $"{Math.Round(_zoom * 100):0}%";
            _syncSlider = false;
            RedrawRuler();
            return;
        }

        var vms = new List<LineVM>(lines.Count);
        foreach (var line in lines)
        {
            vms.Add(new LineVM
            {
                Text = line.Text,
                FontSize = line.FontSize * _zoom,
                LineHeight = line.LineHeight * _zoom,
                FontFamily = new FontFamily(line.FontFamily),
                FontWeight = line.Bold ? FontWeights.Bold : FontWeights.Normal,
                Foreground = line.IsHeading ? _headingBrush : _bodyBrush,
                Margin = new Thickness(0, line.MarginTop * _zoom, 0, 0)
            });
        }
        LinesHost.ItemsSource = vms;

        PageStatusText.Text = $"第 {status.Page} 页，共 {status.Total} 页";
        WordCountText.Text = $"{status.Words:N0} 个字";

        _syncSlider = true;
        ZoomSlider.Value = Math.Round(_zoom * 100);
        ZoomText.Text = $"{Math.Round(_zoom * 100):0}%";
        _syncSlider = false;

        RedrawRuler();
    }

    private void RedrawRuler()
    {
        RulerCanvas.Children.Clear();
        double width = RulerCanvas.ActualWidth;
        if (width < 40) return;

        double pageWidth = PageW * _zoom;
        double left = (width - pageWidth) / 2;
        double contentLeft = left + MarginX * _zoom;
        double contentRight = left + pageWidth - MarginX * _zoom;

        var outside = new Rectangle
        {
            Width = width,
            Height = 21,
            Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8))
        };
        RulerCanvas.Children.Add(outside);

        var band = new Rectangle
        {
            Width = Math.Max(0, contentRight - contentLeft),
            Height = 21,
            Fill = Brushes.White
        };
        Canvas.SetLeft(band, contentLeft);
        RulerCanvas.Children.Add(band);

        double step = 24 * _zoom;
        if (step < 6) step = 6;
        int index = 0;
        for (double x = contentLeft; x <= contentRight + 0.5; x += step, index++)
        {
            bool major = index % 4 == 0;
            var tick = new Rectangle
            {
                Width = 1,
                Height = major ? 7 : 4,
                Fill = new SolidColorBrush(Color.FromRgb(0x9C, 0x9C, 0x9C))
            };
            Canvas.SetLeft(tick, x);
            Canvas.SetTop(tick, 21 - (major ? 7 : 4));
            RulerCanvas.Children.Add(tick);
        }

        int label = 0;
        for (double x = contentLeft; x <= contentRight + 0.5; x += step * 4, label++)
        {
            var text = new TextBlock
            {
                Text = (label + 1).ToString(),
                FontSize = Math.Max(7, 8.5 * _zoom),
                Foreground = new SolidColorBrush(Color.FromRgb(0x7E, 0x7E, 0x7E))
            };
            Canvas.SetLeft(text, x + 2.5);
            Canvas.SetTop(text, 1);
            RulerCanvas.Children.Add(text);
        }

        var line = new Rectangle
        {
            Width = width,
            Height = 1,
            Fill = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD))
        };
        Canvas.SetTop(line, 20);
        RulerCanvas.Children.Add(line);
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || clicked.Parent is not Panel panel) return;
        if (clicked.Content as string == "帮助")
        {
            clicked.IsChecked = false;
            HelpRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        foreach (var child in panel.Children)
        {
            if (child is ToggleButton tab && !ReferenceEquals(tab, clicked))
                tab.IsChecked = false;
        }
        clicked.IsChecked = true;
        if (clicked.Content as string == "文件")
            OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnNoop(object sender, RoutedEventArgs e) { }

    private void OnFind(object sender, RoutedEventArgs e) => NavRequested?.Invoke(this, System.EventArgs.Empty);

    private void OnFontBigger(object sender, RoutedEventArgs e) => FontStepRequested?.Invoke(this, 1);

    private void OnFontSmaller(object sender, RoutedEventArgs e) => FontStepRequested?.Invoke(this, -1);

    private void OnZoomSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncSlider || !IsLoaded || ZoomText == null) return;
        ZoomText.Text = $"{e.NewValue:0}%";
        ZoomRequested?.Invoke(this, e.NewValue / 100.0);
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomRequested?.Invoke(this, Math.Min(2.5, _zoom + 0.1));

    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomRequested?.Invoke(this, Math.Max(0.4, _zoom - 0.1));
}
