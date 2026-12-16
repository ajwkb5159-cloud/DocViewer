using System.Globalization;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Media;

namespace DocViewer.Core;

/// <summary>
/// 把章节内容切成“一页一页”的固定行。所有尺寸以 96 DPI 的 DIP 计算。
/// Word / PDF 的缩放只影响绘制，不影响分页；Excel 会按缩放换算表格可用高度。
/// </summary>
public static class Paginator
{
    private const string NoLineStart = "，。、；：？！）】》」』”’…—·%,.;:?!)]}>";
    private const string NoLineEnd = "（【《「『“‘([{<";

    public static List<List<PageLine>> Paginate(IReadOnlyList<Paragraph> paragraphs, PaginateConfig cfg)
    {
        var pages = new List<List<PageLine>>();
        foreach (var _ in Steps(paragraphs, cfg, pages)) { }
        return pages;
    }

    // WPF text measurement stays on its owning dispatcher. Yield between small batches,
    // including individual wrapped lines of a very long paragraph.
    public static async Task<List<List<PageLine>>> PaginateAsync(IReadOnlyList<Paragraph> paragraphs,
        PaginateConfig cfg, CancellationToken ct)
    {
        var pages = new List<List<PageLine>>();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        foreach (var _ in Steps(paragraphs, cfg, pages))
        {
            if (timer.ElapsedMilliseconds < 4) continue;
            await Dispatcher.Yield(DispatcherPriority.Background);
            ct.ThrowIfCancellationRequested();
            timer.Restart();
        }
        return pages;
    }

    private static IEnumerable<int> Steps(IReadOnlyList<Paragraph> paragraphs,
        PaginateConfig cfg, List<List<PageLine>> pages) =>
        cfg.RowsMode ? PaginateRows(paragraphs, cfg, pages) : PaginateLines(paragraphs, cfg, pages);

    private static IEnumerable<int> PaginateRows(IReadOnlyList<Paragraph> paragraphs, PaginateConfig cfg,
        List<List<PageLine>> pages)
    {
        var page = new List<PageLine>();
        double used = 0;
        double limit = Math.Max(1, cfg.Height);

        foreach (var p in paragraphs)
        {
            if (string.IsNullOrWhiteSpace(p.Text)) continue;

            // The first oversized paragraph should start below the heading, not on an empty next page.
            double available = page.Count == 1 && page[0].IsHeading && !p.IsHeading
                && limit - used >= cfg.BodyLine + 5 ? limit - used : limit;
            foreach (var (chunk, height) in SplitOversized(p.Text, p.IsHeading, cfg, limit, available))
            {
                if (page.Count > 0 && used + height > limit + 0.5)
                {
                    pages.Add(page);
                    page = new List<PageLine>();
                    used = 0;
                }

                page.Add(new PageLine
                {
                    Text = chunk,
                    IsHeading = p.IsHeading,
                    FontFamily = cfg.BodyFamily,
                    FontSize = cfg.BodySize,
                    LineHeight = cfg.BodyLine,
                    Bold = p.IsHeading,
                    RowHeight = height
                });
                used += height;
                yield return 0;
            }
        }

        if (page.Count > 0) pages.Add(page);
        if (pages.Count == 0) pages.Add(new List<PageLine>());
    }

    private static double MeasureRowHeight(string text, bool heading, PaginateConfig cfg)
    {
        if (cfg.MeasureRow != null)
            return Math.Max(4, cfg.MeasureRow(text, heading));
        return Math.Max(20, (heading ? cfg.HeadLine : cfg.BodyLine) + 4);
    }

    /// <summary>
    /// Excel 里一段文字如果高过整页，按能放下的最大前缀拆成多行，续段加“（续）”。
    /// 不拆的话超长段落会被行高裁掉。
    /// </summary>
    private static IEnumerable<(string Text, double Height)> SplitOversized(string text, bool heading,
        PaginateConfig cfg, double limit, double available)
    {
        double measured = MeasureRowHeight(text, heading, cfg);
        if (measured <= available)
        {
            yield return (text, measured);
            yield break;
        }

        string remaining = text;
        bool first = true;
        while (remaining.Length > 0)
        {
            string prefixText = first ? "" : "（续）";
            string full = prefixText + remaining;
            double fullHeight = first ? measured : MeasureRowHeight(full, heading, cfg);
            double capacity = first ? available : limit;
            if (fullHeight <= capacity || remaining.Length == 1)
            {
                yield return (full, fullHeight);
                yield break;
            }

            int lo = 1, hi = remaining.Length - 1, best = 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                string candidate = prefixText + remaining[..mid];
                if (MeasureRowHeight(candidate, heading, cfg) <= capacity)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            var chunk = prefixText + remaining[..best];
            yield return (chunk, MeasureRowHeight(chunk, heading, cfg));
            remaining = remaining[best..];
            first = false;
        }
    }

    private static IEnumerable<int> PaginateLines(IReadOnlyList<Paragraph> paragraphs, PaginateConfig cfg, List<List<PageLine>> pages)
    {
        var lines = new List<PageLine>();
        double pendingTop = 0;

        foreach (var p in paragraphs)
        {
            bool heading = p.IsHeading;
            string family = heading ? cfg.HeadFamily : cfg.BodyFamily;
            double size = heading ? cfg.HeadSize : cfg.BodySize;
            double lineHeight = heading ? cfg.HeadLine : cfg.BodyLine;

            if (string.IsNullOrWhiteSpace(p.Text))
            {
                lines.Add(new PageLine
                {
                    Text = "",
                    FontFamily = cfg.BodyFamily,
                    FontSize = cfg.BodySize,
                    LineHeight = cfg.BodyLine,
                    MarginTop = 0
                });
                continue;
            }

            // 中文正文首行缩进两个全角空格
            string text = heading ? p.Text : "　　" + p.Text;
            var wrapped = WrapText(text, cfg.Width, family, size, heading);

            int i = 0;
            foreach (var part in wrapped)
            {
                double marginTop = i == 0 ? pendingTop + (heading ? cfg.HeadSpaceBefore : 0) : 0;
                pendingTop = 0;
                lines.Add(new PageLine
                {
                    Text = part,
                    IsHeading = heading,
                    FontFamily = family,
                    FontSize = size,
                    LineHeight = lineHeight,
                    Bold = heading,
                    MarginTop = marginTop
                });
                i++;
                yield return 0;
            }

            if (heading) pendingTop = cfg.HeadSpaceAfter;
        }

        var page = new List<PageLine>();
        double used = 0;

        foreach (var line in lines)
        {
            double height = line.LineHeight + line.MarginTop;
            if (page.Count > 0 && used + height > cfg.Height + 0.5)
            {
                pages.Add(page);
                page = new List<PageLine>();
                used = 0;
                line.MarginTop = 0;
                height = line.LineHeight;
            }
            page.Add(line);
            used += height;
        }

        if (page.Count > 0) pages.Add(page);
        if (pages.Count == 0) pages.Add(new List<PageLine>());
    }

    private static IEnumerable<string> WrapText(string text, double maxWidth, string family, double size, bool bold)
    {
        if (text.Length == 0)
        {
            yield return "";
            yield break;
        }

        var typeface = new Typeface(new FontFamily(family), FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);

        double Measure(string s)
        {
            if (s.Length == 0) return 0;
            var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                typeface, size, Brushes.Black, null, TextFormattingMode.Display, 1.0);
            return ft.WidthIncludingTrailingWhitespace;
        }

        string remaining = text;
        while (remaining.Length > 0)
        {
            int bound = Math.Min(remaining.Length, 128);
            while (bound < remaining.Length && Measure(remaining[..bound]) <= maxWidth)
                bound = Math.Min(remaining.Length, bound * 2);
            if (bound == remaining.Length && Measure(remaining) <= maxWidth)
            {
                yield return remaining.TrimEnd();
                break;
            }

            int lo = 1, hi = bound - 1, best = 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (Measure(remaining[..mid]) <= maxWidth)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            // 行首禁则：标点不放在行首
            while (best < remaining.Length && NoLineStart.IndexOf(remaining[best]) >= 0) best++;
            // 行尾禁则：左括号不留在行尾
            if (best > 1 && NoLineEnd.IndexOf(remaining[best - 1]) >= 0) best--;
            // 英文单词尽量不拆
            if (best > 1 && best < remaining.Length && IsLatin(remaining[best - 1]) && IsLatin(remaining[best]))
            {
                int back = best;
                while (back > 0 && IsLatin(remaining[back - 1])) back--;
                if (back > 0) best = back;
            }
            if (best < 1) best = 1;

            yield return remaining[..best].TrimEnd();
            remaining = remaining[best..];

            int lead = 0;
            while (lead < remaining.Length && (remaining[lead] == ' ' || remaining[lead] == '\u3000')) lead++;
            remaining = remaining[lead..];
        }
    }

    private static bool IsLatin(char c) => c < 128 && char.IsLetterOrDigit(c);
}
