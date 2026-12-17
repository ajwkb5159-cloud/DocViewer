namespace DocViewer.Core.Online;

public sealed class OnlineChapterResult
{
    public ChapterAccess Status { get; private init; }
    public bool Ok => Status == ChapterAccess.Complete;
    public List<Paragraph> Paragraphs { get; private init; } = new();
    public string Error { get; private init; } = "";
    public bool IsUnavailable => !Ok && Status != ChapterAccess.TemporaryFailure;

    private OnlineChapterResult() { }

    public static OnlineChapterResult Success(List<Paragraph> paragraphs) =>
        new() { Status = ChapterAccess.Complete, Paragraphs = paragraphs };

    public static OnlineChapterResult Failure(ChapterAccess status) =>
        new() { Status = status, Error = ChapterChecks.Message(status) };

    public static OnlineChapterResult Failure(string message) =>
        new() { Status = ChapterAccess.TemporaryFailure, Error = message };
}

/// <summary>
/// 在线书源入口：搜索、拉目录、按章实时取正文。
/// 不落盘、不后台下载；正文缓存仅在当前阅读会话内有效。
/// </summary>
public sealed class OnlineLibrary
{
    public static OnlineLibrary Instance { get; } = new();

    private readonly Dictionary<string, IOnlineSource> _sources = new(StringComparer.OrdinalIgnoreCase);

    public ReaderAccounts Accounts { get; } = new();
    public event Action<string>? SourceChanged;

    private OnlineLibrary()
    {
        Accounts.Changed += id =>
        {
            SourceChanged?.Invoke(id);
            if (id.Equals("qidian", StringComparison.OrdinalIgnoreCase) &&
                Accounts.Find(id)?.State != LoginState.SignedIn)
                QidianWebReader.Instance.Reset();
        };
        AppPaths.Ensure();
        WebAccounts.RegisterBuiltins(Accounts);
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
            "qidian" => new QidianSource(definition),
            _ => new CustomSource(definition)
        };
        _sources[sourceId] = source;
        return source;
    }

    public void ReloadSources(string? changed = null)
    {
        _sources.Clear();
        SourceStore.Reload();
        SourceChanged?.Invoke(changed ?? "");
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

    /// <summary>从书源请求并检查一章正文。缓存命中和重复请求由本次阅读会话处理。</summary>
    public async Task<OnlineChapterResult> FetchChapterAsync(Book book, int index, CancellationToken ct)
    {
        // ChapterPrefetcher owns deduplication within this book/session. Never join an old account's request.
        if ((uint)index >= book.Chapters.Count) return OnlineChapterResult.Failure("章节不存在");
        var chapter = book.Chapters[index];
        try
        {
            var source = GetSource(book.SourceId) ??
                         throw new InvalidOperationException("书源不存在：" + book.SourceId);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));

            if (!source.Definition.Enabled) return OnlineChapterResult.Failure("当前书源已禁用");
            var info = new OnlineChapterInfo
            {
                Id = chapter.RemoteId,
                Title = chapter.Title,
                Index = index + 1,
                WordCount = chapter.WordCount,
                IsVip = chapter.IsVip
            };
            string text = await ReadCheckedAsync(source, book.RemoteId, info, timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            var body = ContentParser.ToParagraphs(text, isHtml: false);
            if (body.Count == 0)
                throw new InvalidOperationException("接口返回的正文为空");

            return OnlineChapterResult.Success(BuildParagraphs(chapter, body));
        }
        catch (ChapterAccessException ex) { return OnlineChapterResult.Failure(ex.Status); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return OnlineChapterResult.Failure(ChapterAccess.TemporaryFailure);
        }
    }

    internal async Task<string> ReadCheckedAsync(IOnlineSource source, string bookId, OnlineChapterInfo chapter,
        CancellationToken ct)
    {
        // Public reading is authoritative: catalog VIP flags are only hints (Zongheng/Fanqie often mark
        // public chapters as paid). Only when the public path cannot produce a complete chapter do we
        // ask the official web session, and a signed-out provider just tells the reader to sign in.
        var provider = Accounts.Find(source.Id);
        string raw;
        try
        {
            raw = await source.GetChapterTextAsync(bookId, chapter, ct).ConfigureAwait(false);
        }
        catch (ChapterAccessException publicDenied) when (provider != null &&
            publicDenied.Status is ChapterAccess.Trial or ChapterAccess.Incomplete or
                ChapterAccess.PendingIntegration or ChapterAccess.SignInRequired)
        {
            if (provider.State is LoginState.SignedOut or LoginState.Expired)
                throw new ChapterAccessException(ChapterAccess.SignInRequired);
            if (provider.State != LoginState.SignedIn) throw;
            raw = await Accounts.ReadAsync(source.Id, bookId, chapter, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        ChapterChecks.Verify(raw, chapter.WordCount);
        return raw;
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
        QidianWebReader.Instance.Shutdown();
    }
}
