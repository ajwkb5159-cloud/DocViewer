using System.Windows;
using System.Windows.Media;
using DocViewer.Core;

namespace DocViewer.Skins;

public enum PageNav
{
    First,
    Prev,
    Next,
    Last
}

/// <summary>一套“外壳”（Word / Excel / PDF）需要向外暴露的能力。</summary>
public interface IBookSkin
{
    SkinKind Kind { get; }
    string FileName { get; }
    string WindowSuffix { get; }
    string IconName { get; }
    double PageViewportHeight { get; }
    double FitZoom { get; }

    PaginateConfig CreateConfig(double fontScale, double zoom);
    void Render(IReadOnlyList<PageLine> lines, PageStatus status);

    event EventHandler<double>? ZoomRequested;
    event EventHandler<int>? FontStepRequested;
    event EventHandler<PageNav>? PageNavRequested;
    event EventHandler? OpenRequested;
    event EventHandler? NavRequested;
    event EventHandler? HelpRequested;
}

public sealed class LineVM
{
    public string Text { get; init; } = "";
    public double FontSize { get; init; }
    public double LineHeight { get; init; }
    public FontFamily FontFamily { get; init; } = new("宋体");
    public FontWeight FontWeight { get; init; } = FontWeights.Normal;
    public Brush Foreground { get; init; } = Brushes.Black;
    public Thickness Margin { get; init; }
}
