using System.Windows;
using System.Windows.Controls;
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

/// <summary>Retain the text elements across turns, with no binding/template rebuild per line.</summary>
internal static class PageText
{
    private static readonly FontFamily MessageFont = new("微软雅黑");
    public static void Render(StackPanel host, IReadOnlyList<PageLine> lines, PageStatus status,
        Brush heading, Brush body)
    {
        int count = status.IsLoading ? 1 : lines.Count;
        var children = host.Children;
        if (children.Count > count) children.RemoveRange(count, children.Count - count);
        for (int i = 0; i < count; i++)
        {
            if (i == children.Count)
                children.Add(new TextBlock { LineStackingStrategy = LineStackingStrategy.BlockLineHeight });
            var text = (TextBlock)children[i];
            if (status.IsLoading)
            {
                text.Text = string.IsNullOrWhiteSpace(status.LoadingText) ? PageStatus.LoadingDots : status.LoadingText;
                text.FontFamily = MessageFont;
                text.FontSize = 15 * status.Zoom;
                text.LineHeight = 28 * status.Zoom;
                text.FontWeight = FontWeights.Normal;
                text.Foreground = Brushes.Gray;
                text.Margin = new Thickness(0, 160 * status.Zoom, 0, 0);
                return;
            }
            var line = lines[i];
            text.Text = line.Text;
            if (text.FontFamily.Source != line.FontFamily) text.FontFamily = new FontFamily(line.FontFamily);
            text.FontSize = line.FontSize * status.Zoom;
            text.LineHeight = line.LineHeight * status.Zoom;
            text.FontWeight = line.Bold ? FontWeights.Bold : FontWeights.Normal;
            text.Foreground = line.IsHeading ? heading : body;
            text.Margin = new Thickness(0,line.MarginTop * status.Zoom,0,0);
        }
    }
}
