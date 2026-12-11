using System.Collections.Concurrent;

namespace DocViewer.Core.Online;

public sealed class OnlineChapterResult
{
    public bool Ok { get; init; }
    public List<Paragraph> Paragraphs { get; init; } = new();
    public string Error { get; init; } = "";
    public bool IsUnavailable { get; init; }

    public static OnlineChapterResult Success(List<Paragraph> paragraphs) => new() { Ok = true, Paragraphs = paragraphs };

    public static OnlineChapterResult Failure(string error) => new()
    {
        Ok = false,
        Error = error,
        IsUnavailable = error.Contains("会员", StringComparison.Ordinal) ||
                        error.Contains("SVIP", StringComparison.Ordinal) ||
                        error.Contains("锁定", StringComparison.Ordinal) ||
                        error.Contains("付费", StringComparison.Ordinal) ||
                        error.Contains("试读", StringComparison.Ordinal)
    };
}

/// <summary>
/// 在线书源入口：搜索、拉目录、按章实时取正文。
/// 不落盘、不后台下载；已读章节只留在当前 Book 对象里，翻回去不重复请求。
/// </summary>
public sealed class OnlineLibrary
{
    public static OnlineLibrary Instance { get; } = new();

    private readonly Dictionary<string, IOnlineSource> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<OnlineChapterResult>> _inflight = new();

    private OnlineLibrary()
    {
        AppPaths.Ensure();
    }

    public IReadOnlyList<SourceDefinition> Sources => SourceStore.All;

    public IOnlineSource? GetSource(string sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId)) return null;
        if (_sources.TryGetValue(sourceId, out var cached)) return cached;

        var definition = SourceStore.Find(sourceId);
        if (definition == null) return null;

        IOnlineSource source = definition.Id.ToLowerInvariant() switch
        {
            "qimao" => new QimaoSource(definition),
            "fanqie" => new FanqieSource(definition),
            "zongheng" => new ZonghengSource(definition),
            _ => new CustomSource(definition)
        };
        _sources[sourceId] = source;
        return source;
    }

    public void ReloadSources()
    {
        _sources.Clear();
        SourceStore.Reload();
    }

    public async Task<IReadOnlyList<OnlineBookInfo>> SearchAsync(string sourceId, string keyword, int page,
        CancellationToken ct)
    {
        var source = GetSource(sourceId) ?? throw new InvalidOperationException("书源不存在：" + sourceId);
        if (!source.Definition.Enabled) throw new InvalidOperationException("书源已禁用：" + source.Name);
        return await source.SearchAsync(keyword, page, ct).ConfigureAwait(false);
    }

    public async Task<Book> OpenBookAsync(string sourceId, string bookId, CancellationToken ct,
        OnlineBookInfo? known = null)
    {
        var source = GetSource(sourceId) ?? throw new InvalidOperationException("书源不存在：" + sourceId);
        if (!source.Definition.Enabled) throw new InvalidOperationException("书源已禁用：" + source.Name);

        bool needInfo = known == null ||
                        string.IsNullOrWhiteSpace(known.Name) ||
                        (string.IsNullOrWhiteSpace(known.Author) && string.IsNullOrWhiteSpace(known.Intro));

        var catalogTask = source.GetCatalogAsync(bookId, ct);
        var infoTask = needInfo
            ? source.GetBookInfoAsync(bookId, ct)
            : Task.FromResult<OnlineBookInfo?>(known);
        await Task.WhenAll(catalogTask, infoTask).ConfigureAwait(false);

        var catalog = await catalogTask.ConfigureAwait(false);
        var info = await infoTask.ConfigureAwait(false) ?? known;
        if (catalog.Count == 0) throw new InvalidOperationException("目录为空，无法阅读");

        if (info == null)
        {
            info = new OnlineBookInfo { SourceId = sourceId, BookId = bookId };
        }
        else if (info != known)
        {
            // 详情接口缺字段时，用列表/历史里的已知信息补齐
            if (known != null)
            {
                if (string.IsNullOrWhiteSpace(info.Name)) info.Name = known.Name;
                if (string.IsNullOrWhiteSpace(info.Author)) info.Author = known.Author;
                if (string.IsNullOrWhiteSpace(info.Intro)) info.Intro = known.Intro;
                if (string.IsNullOrWhiteSpace(info.LastChapter)) info.LastChapter = known.LastChapter;
                if (string.IsNullOrWhiteSpace(info.Category)) info.Category = known.Category;
            }
        }
        info.SourceId = sourceId;
        info.BookId = bookId;

        var book = new Book
        {
            SourceId = sourceId,
            RemoteId = bookId,
            Name = info.Name is { Length: > 0 } name ? name : catalog[0].Title,
            Author = info.Author,
            Intro = info.Intro
        };

        for (int i = 0; i < catalog.Count; i++)
        {
            var item = catalog[i];
            book.Chapters.Add(new Chapter
            {
                Title = item.Title,
                RemoteId = item.Id,
                WordCount = item.WordCount,
                IsVip = item.IsVip,
                IsLoaded = false
            });
        }

        book.Recount();
        return book;
    }

    public bool SupportsDiscover(string sourceId)
    {
        return GetSource(sourceId) is IDiscoverSource;
    }

    public async Task<IReadOnlyList<DiscoverSection>> GetDiscoverSectionsAsync(string sourceId,
        CancellationToken ct)
    {
        var source = GetSource(sourceId) ?? throw new InvalidOperationException("书源不存在：" + sourceId);
        if (!source.Definition.Enabled) throw new InvalidOperationException("书源已禁用：" + source.Name);
        return source is IDiscoverSource discover
            ? await discover.GetSectionsAsync(ct).ConfigureAwait(false)
            : Array.Empty<DiscoverSection>();
    }

    public async Task<IReadOnlyList<OnlineBookInfo>> GetSectionBooksAsync(string sourceId, string sectionId,
        int page, CancellationToken ct)
    {
        var source = GetSource(sourceId) ?? throw new InvalidOperationException("书源不存在：" + sourceId);
        if (!source.Definition.Enabled) throw new InvalidOperationException("书源已禁用：" + source.Name);
        if (source is not IDiscoverSource discover)
            throw new InvalidOperationException("该来源暂不支持书库浏览");
        return await discover.GetSectionBooksAsync(sectionId, page, ct).ConfigureAwait(false);
    }

    /// <summary>取一章正文：已读过的直接返回内存里的段落，否则实时请求接口。</summary>
    public async Task<OnlineChapterResult> FetchChapterAsync(Book book, int index, CancellationToken ct)
    {
        if (index < 0 || index >= book.Chapters.Count)
            return OnlineChapterResult.Failure("章节不存在");

        var chapter = book.Chapters[index];
        if (chapter.IsLoaded && chapter.Paragraphs.Count > 0)
            return OnlineChapterResult.Success(chapter.Paragraphs);

        string key = book.SourceId + "|" + book.RemoteId + "|" + index + "|" + chapter.RemoteId;
        var task = _inflight.GetOrAdd(key, _ => FetchCoreAsync(book, index, ct));
        try
        {
            return await task.ConfigureAwait(false);
        }
        finally
        {
            // 只移除自己创建的那个任务；前台/预取交替时不要误删同一章的新请求
            ((ICollection<KeyValuePair<string, Task<OnlineChapterResult>>>)_inflight)
                .Remove(new KeyValuePair<string, Task<OnlineChapterResult>>(key, task));
        }
    }

    private async Task<OnlineChapterResult> FetchCoreAsync(Book book, int index, CancellationToken ct)
    {
        var chapter = book.Chapters[index];
        try
        {
            var source = GetSource(book.SourceId) ??
                         throw new InvalidOperationException("书源不存在：" + book.SourceId);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));

            string text = await source.GetChapterTextAsync(book.RemoteId, new OnlineChapterInfo
            {
                Id = chapter.RemoteId,
                Title = chapter.Title,
                Index = index + 1,
                WordCount = chapter.WordCount,
                IsVip = chapter.IsVip
            }, timeout.Token).ConfigureAwait(false);

            var body = ContentParser.ToParagraphs(text, isHtml: false);
            if (body.Count == 0)
                throw new InvalidOperationException("接口返回的正文为空");

            return OnlineChapterResult.Success(BuildParagraphs(chapter, body));
        }
        catch (OperationCanceledException)
        {
            return OnlineChapterResult.Failure("本章加载已取消");
        }
        catch (Exception ex)
        {
            return OnlineChapterResult.Failure(ex.Message);
        }
    }

    private static List<Paragraph> BuildParagraphs(Chapter chapter, IEnumerable<string> body)
    {
        var paragraphs = new List<Paragraph>();
        if (!string.IsNullOrWhiteSpace(chapter.Title))
            paragraphs.Add(new Paragraph { Text = chapter.Title, IsHeading = true });
        foreach (string line in body)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            paragraphs.Add(new Paragraph { Text = line });
        }
        return paragraphs;
    }

    public void Shutdown()
    {
        SidecarClient.Instance.Stop();
    }
}
