using System.Windows.Threading;

namespace DocViewer.Core;

/// <summary>A page table is tied to the exact paragraph list and measurements used to produce it.</summary>
internal sealed class ChapterLayout
{
    public List<List<PageLine>> Pages { get; }
    public int[] FirstRow { get; }
    private readonly int[] _offsets;

    public ChapterLayout(List<List<PageLine>> pages)
    {
        Pages = pages;
        FirstRow = new int[pages.Count];
        _offsets = new int[pages.Count];
        for (int i = 1; i < pages.Count; i++)
        {
            FirstRow[i] = FirstRow[i - 1] + pages[i - 1].Count;
            _offsets[i] = _offsets[i - 1] + pages[i - 1].Sum(line =>
                line.Text.Count(c => !char.IsWhiteSpace(c)) -
                (line.RowHeight > 0 && line.Text.StartsWith("（续）",StringComparison.Ordinal) ? 3 : 0));
        }
    }

    public int Offset(int page) => _offsets[Math.Clamp(page, 0, _offsets.Length - 1)];
    public int FindPage(int offset) => Math.Max(0, Array.FindLastIndex(_offsets, x => x <= offset));
}

internal sealed class PageLayoutCache
{
    private record Entry(List<Paragraph> Content, ChapterLayout Layout);
    private readonly Dictionary<int, Entry> _pages = new();
    private (SkinKind Skin, double Scale, double Width, double Height)? _key;
    private CancellationTokenSource? _warming;
    private int _warmingIndex = -1;
    private int _center = -1;
    public int Count => _pages.Count;

    public bool Configure(SkinKind skin, double scale, PaginateConfig config)
    {
        var key = (skin, scale, config.Width, config.Height);
        if (_key == key) return false;
        Clear();
        _key = key;
        return true;
    }

    public ChapterLayout? Find(int index, Chapter chapter) =>
        _pages.TryGetValue(index, out var entry) && ReferenceEquals(entry.Content, chapter.Paragraphs)
            ? entry.Layout : null;

    public void Put(int index, Chapter chapter, ChapterLayout layout) =>
        _pages[index] = new Entry(chapter.Paragraphs, layout);

    public void Center(int index)
    {
        if (index == _center) return;
        _center = index;
        StopWarming();
        foreach (int old in _pages.Keys.Where(i => Math.Abs(i - index) > 1).ToArray())
            _pages.Remove(old);
    }

    public void Evict(int index)
    {
        _pages.Remove(index);
        if (_warmingIndex == index) StopWarming();
    }

    public void StopWarming()
    {
        _warming?.Cancel();
        _warming = null;
        _warmingIndex = -1;
    }

    public void Clear()
    {
        StopWarming();
        _pages.Clear();
        _key = null;
        _center = -1;
    }

    public async Task WarmAsync(Book book, int direction, PaginateConfig cfg)
    {
        if (_warming != null || _center < 0) return;
        using var job = new CancellationTokenSource();
        _warming = job;
        try
        {
            foreach (int i in new[] { _center + direction, _center - direction })
            {
                if ((uint)i >= book.Chapters.Count) continue;
                var ch = book.Chapters[i];
                if (!ch.IsLoaded || Find(i, ch) != null) continue;
                _warmingIndex = i;
                var content = ch.Paragraphs;
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                job.Token.ThrowIfCancellationRequested();
                var pages = await Paginator.PaginateAsync(content, cfg, job.Token);
                if (!job.IsCancellationRequested && ch.IsLoaded && ReferenceEquals(ch.Paragraphs, content))
                    Put(i, ch, new ChapterLayout(pages));
            }
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        finally
        {
            if (_warming == job) { _warming = null; _warmingIndex = -1; }
        }
    }
}
