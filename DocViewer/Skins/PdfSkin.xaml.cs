using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DocViewer.Core;

namespace DocViewer.Skins;

public partial class PdfSkin : UserControl, IBookSkin
{
    private const double PageW = 794;
    private const double PageH = 1123;
    private const double MarginLeft = 72;
    private const double MarginRight = 72;
    private const double MarginTop = 72;
    private const double MarginBottom = 90;

    private double _zoom = 1;
    private readonly SolidColorBrush _headingBrush = new(Color.FromRgb(0x1F, 0x3B, 0x5E));
    private readonly SolidColorBrush _bodyBrush = new(Color.FromRgb(0x1A, 0x1A, 0x1A));

    public event EventHandler<double>? ZoomRequested;
    public event EventHandler<int>? FontStepRequested;
    public event EventHandler<PageNav>? PageNavRequested;
    public event EventHandler? OpenRequested;
    public event EventHandler? NavRequested;
    public event EventHandler? HelpRequested;

    public PdfSkin()
    {
        InitializeComponent();
    }

    public SkinKind Kind => SkinKind.Pdf;
    public string FileName => "2026年度部门工作总结.pdf";
    public string WindowSuffix => " - Adobe Acrobat Reader DC";
    public string IconName => "pdf.ico";

    public double PageViewportHeight => Math.Max(200, PageScroll.ActualHeight - 30);
    public double FitZoom => Math.Clamp(PageViewportHeight / PageH, 0.4, 2.0);

    public PaginateConfig CreateConfig(double fontScale, double zoom) => new()
    {
        Width = PageW - MarginLeft - MarginRight,
        Height = PageH - MarginTop - MarginBottom,
        BodyFamily = "宋体",
        BodySize = 16 * fontScale,
        BodyLine = 28 * fontScale,
        HeadFamily = "微软雅黑",
        HeadSize = 20 * fontScale,
        HeadLine = 30 * fontScale,
        HeadSpaceBefore = 18 * fontScale,
        HeadSpaceAfter = 8 * fontScale
    };

    public void Render(IReadOnlyList<PageLine> lines, PageStatus status)
    {
        _zoom = status.Zoom;

        PageBorder.Width = PageW * _zoom;
        PageBorder.Height = PageH * _zoom;

        LinesHost.Margin = new Thickness(
            MarginLeft * _zoom,
            MarginTop * _zoom,
            MarginRight * _zoom,
            MarginBottom * _zoom);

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
            FooterText.Text = "";
            PageBox.Text = status.IsError ? "!" : "…";
            ZoomText.Text = $"{Math.Round(_zoom * 100):0}%";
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

        FooterText.Text = $"{status.Page}";
        FooterText.FontSize = 10 * _zoom;
        FooterText.Margin = new Thickness(0, 0, 0, 40 * _zoom);

        PageBox.Text = $"{status.Page} / {status.Total}";
        ZoomText.Text = $"{Math.Round(_zoom * 100):0}%";
    }

    private void OnNoop(object sender, RoutedEventArgs e) { }

    private void OnFileMenu(object sender, System.Windows.Input.MouseButtonEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);

    private void OnHelp(object sender, System.Windows.Input.MouseButtonEventArgs e) => HelpRequested?.Invoke(this, EventArgs.Empty);

    private void OnFirstPage(object sender, RoutedEventArgs e) => PageNavRequested?.Invoke(this, PageNav.First);

    private void OnPrevPage(object sender, RoutedEventArgs e) => PageNavRequested?.Invoke(this, PageNav.Prev);

    private void OnNextPage(object sender, RoutedEventArgs e) => PageNavRequested?.Invoke(this, PageNav.Next);

    private void OnLastPage(object sender, RoutedEventArgs e) => PageNavRequested?.Invoke(this, PageNav.Last);

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomRequested?.Invoke(this, Math.Min(2.5, _zoom + 0.1));

    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomRequested?.Invoke(this, Math.Max(0.4, _zoom - 0.1));
}
