using System.Text.Json;
using System.Text.RegularExpressions;

namespace DocViewer.Core.Online;

/// <summary>
/// 番茄小说。搜索/目录走官网接口；正文优先本机 fqsidecar（App 协议，能读全书），
/// 回退网页 SSR + PUA 字体映射（未登录只能读前若干章）。
/// </summary>
public sealed class FanqieSource : IOnlineSource, IDiscoverSource, ISessionChapterSource
{
    private static readonly TimeSpan LegTimeout = TimeSpan.FromSeconds(20);
    private const string BaseUrl = "https://fanqienovel.com";
    private static readonly Regex UndefinedValue = new(@":\s*undefined", RegexOptions.Compiled);

    private readonly SourceDefinition _definition;
    private IReadOnlyList<DiscoverSection>? _sections;

    public FanqieSource(SourceDefinition definition)
    {
        _definition = definition;
    }

    public SourceDefinition Definition => _definition;
    public string Id => _definition.Id;
    public string Name => _definition.Name;

    public async Task<IReadOnlyList<OnlineBookInfo>> SearchAsync(string keyword, int page, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return Array.Empty<OnlineBookInfo>();

        try
        {
            var mobile = await SearchMobileAsync(keyword.Trim(), page, ct).ConfigureAwait(false);
            if (mobile.Count > 0) return mobile;
        }
        catch
        {
            // 移动搜索不可用时走网页接口
        }

        return await SearchWebAsync(keyword.Trim(), page, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> SearchMobileAsync(string keyword, int page,
        CancellationToken ct)
    {
        string url = "https://novel.snssdk.com/api/novel/channel/homepage/search/search/v1/" +
                     "?aid=1967&q=" + HttpSourceClient.UrlEncode(keyword) +
                     "&offset=" + Math.Max(0, page - 1) * 10;
        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(), BaseUrl + "/", ct,
            deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        var books = JsonPath.Select(doc.RootElement, "data.ret_data");
        var result = new List<OnlineBookInfo>();
        foreach (var book in books)
        {
            string id = JsonPath.GetFirstString(book, "book_id", "bookId", "id");
            string name = JsonPath.GetFirstString(book, "title", "book_name", "bookName");
            if (id.Length == 0 || name.Length == 0) continue;

            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = FanqieFont.DecodeList(name),
                Author = FanqieFont.DecodeList(JsonPath.GetFirstString(book, "author", "author_name")),
                Intro = FanqieFont.DecodeList(JsonPath.GetFirstString(book, "abstract", "book_abstract")),
                WordCount = ParseInt(JsonPath.GetFirstString(book, "word_count", "word_number", "words")),
                LastChapter = FanqieFont.DecodeList(JsonPath.GetFirstString(book, "last_chapter_title")),
                Category = JsonPath.GetFirstString(book, "category", "category_name")
            });
        }
        return result;
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> SearchWebAsync(string keyword, int page,
        CancellationToken ct)
    {
        string url = BaseUrl + "/api/author/search/search_book/v1" +
                     "?filter=127%2C127%2C127%2C127" +
                     "&page_count=10" +
                     "&page_index=" + Math.Max(0, page - 1) +
                     "&query_type=0" +
                     "&query_word=" + HttpSourceClient.UrlEncode(keyword);

        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(), BaseUrl + "/", ct,
            deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        var root = doc.RootElement;

        var books = JsonPath.Select(root, "data.search_book_data_list");
        if (books.Count == 0) books = JsonPath.Select(root, "data.book_list");
        if (books.Count == 0) books = JsonPath.Select(root, "data.books");

        var result = new List<OnlineBookInfo>();
        foreach (var book in books)
        {
            string id = JsonPath.GetFirstString(book, "book_id", "bookId", "id");
            string name = FanqieFont.DecodeList(JsonPath.GetFirstString(book, "book_name", "bookName", "title"));
            if (id.Length == 0 || name.Length == 0) continue;

            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = name,
                Author = FanqieFont.DecodeList(JsonPath.GetFirstString(book, "author", "author_name")),
                Intro = FanqieFont.DecodeList(JsonPath.GetFirstString(book, "book_abstract", "abstract", "intro")),
                WordCount = ParseInt(JsonPath.GetFirstString(book, "word_count", "wordCount", "words")),
                LastChapter = FanqieFont.DecodeList(JsonPath.GetFirstString(book, "last_chapter_title")),
                Category = JsonPath.GetFirstString(book, "category", "category_name")
            });
        }
        return result;
    }

    public async Task<OnlineBookInfo?> GetBookInfoAsync(string bookId, CancellationToken ct)
    {
        try
        {
            string url = BaseUrl + "/page/" + HttpSourceClient.UrlEncode(bookId);
            string html = await HttpSourceClient.GetTextAsync(url, WebDefinition(), BaseUrl + "/", ct,
                deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);

            string stateJson = ContentParser.ExtractJsonObject(html, "window.__INITIAL_STATE__") ?? "";
            if (stateJson.Length > 0)
            {
                stateJson = UndefinedValue.Replace(stateJson, ":null");
                using var doc = JsonDocument.Parse(stateJson);
                var page = JsonPath.Select(doc.RootElement, "page");
                if (page.Count > 0)
                {
                    var item = page[0];
                    string name = FanqieFont.DecodeList(JsonPath.GetFirstString(item, "bookName", "book_name"));
                    if (name.Length > 0)
                    {
                        return new OnlineBookInfo
                        {
                            SourceId = Id,
                            BookId = bookId,
                            Name = name,
                            Author = FanqieFont.DecodeList(JsonPath.GetFirstString(item, "authorName", "author_name")),
                            Intro = FanqieFont.DecodeList(JsonPath.GetFirstString(item, "abstract", "bookAbstract")),
                            WordCount = ParseInt(JsonPath.GetFirstString(item, "wordNumber", "word_number")),
                            LastChapter = FanqieFont.DecodeList(JsonPath.GetFirstString(item, "lastChapterTitle")),
                            Category = JsonPath.GetFirstString(item, "category")
                        };
                    }
                }
            }

            var titleMatch = Regex.Match(html, @"<h1[^>]*>(.*?)</h1>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (titleMatch.Success)
            {
                string name = ContentParser.StripHtml(titleMatch.Groups[1].Value);
                if (name.Length > 0)
                    return new OnlineBookInfo { SourceId = Id, BookId = bookId, Name = name };
            }
        }
        catch
        {
            // 详情失败不影响目录
        }
        return null;
    }

    public async Task<IReadOnlyList<DiscoverSection>> GetSectionsAsync(CancellationToken ct)
    {
        if (_sections != null) return _sections;

        var sections = new List<DiscoverSection>();
        try
        {
            string url = "https://novel.snssdk.com/api/novel/channel/homepage/new_category/page/data/v1/?aid=13";
            string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(), BaseUrl + "/", ct,
                deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
            using var doc = HttpSourceClient.ParseJson(text);
            AddCategories(doc.RootElement, "data.boy_category", "male", sections, max: 12);
            AddCategories(doc.RootElement, "data.girl_category", "female", sections, max: 12);
            AddCategories(doc.RootElement, "data.publish_category", "publish", sections, max: 6);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 分类索引失败时回退固定榜单
        }

        if (sections.Count == 0)
        {
            sections.AddRange(new[]
            {
                new DiscoverSection { Id = "rank:1:10", Name = "男频 · 推荐榜" },
                new DiscoverSection { Id = "rank:1:11", Name = "男频 · 完结榜" },
                new DiscoverSection { Id = "rank:1:12", Name = "男频 · 热搜榜" },
                new DiscoverSection { Id = "rank:0:10", Name = "女频 · 推荐榜" },
                new DiscoverSection { Id = "rank:0:11", Name = "女频 · 完结榜" },
                new DiscoverSection { Id = "rank:0:12", Name = "女频 · 热搜榜" }
            });
        }

        _sections = sections;
        return sections;
    }

    private static void AddCategories(JsonElement root, string path, string gender,
        List<DiscoverSection> sections, int max)
    {
        var items = JsonPath.Select(root, path);
        int added = 0;
        foreach (var item in items)
        {
            if (added >= max) break;

            string id = JsonPath.GetFirstString(item, "category_id", "categoryId", "id");
            string name = JsonPath.GetFirstString(item, "category_name", "categoryName", "title");
            if (id.Length == 0 || name.Length == 0) continue;

            string idPrefix = gender == "publish" ? "pub" : "cat";
            string sectionId = idPrefix + ":" + (gender == "female" ? "0" : "1") + ":" + id;
            if (sections.Any(s => s.Id == sectionId)) continue;

            string label = gender switch
            {
                "male" => "男频 · ",
                "female" => "女频 · ",
                _ => "出版 · "
            };
            sections.Add(new DiscoverSection { Id = sectionId, Name = label + name });
            added++;
        }
    }

    public async Task<IReadOnlyList<OnlineBookInfo>> GetSectionBooksAsync(string sectionId, int page,
        CancellationToken ct)
    {
        if (sectionId.StartsWith("rank:", StringComparison.Ordinal))
            return await GetRankBooksAsync(sectionId, page, ct).ConfigureAwait(false);

        return await GetCategoryBooksAsync(sectionId, page, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> GetCategoryBooksAsync(string sectionId, int page,
        CancellationToken ct)
    {
        string[] parts = sectionId.Split(':');
        if (parts.Length < 3)
            throw new InvalidOperationException("番茄书库栏目无效：" + sectionId);

        bool publish = parts[0] == "pub";
        string gender = parts[1];
        string categoryId = parts[2];
        int offset = (Math.Max(1, page) - 1) * 20;

        string url = "https://novel.snssdk.com/api/novel/channel/homepage/new_category/book_list/v1/" +
                     "?aid=1967&app_name=news_article&app_version=9.7.3&channel=tengxun_tt" +
                     "&creation_status=9&device_platform=android&enter_from=novel_category" +
                     "&version_code=973&version_name=9.7.3&word_count=9&os=android" +
                     "&device_type=ProjectTitan&os_api=29&os_version=10" +
                     "&offset=" + offset + "&limit=20&category_id=" + HttpSourceClient.UrlEncode(categoryId) +
                     (publish ? "&genre_type=160" : "&gender=" + gender);

        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(), BaseUrl + "/", ct,
            deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);

        var list = JsonPath.Select(doc.RootElement, "data.data");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.book_list");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.list");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.books");
        return ParseDiscoverBooks(list, decode: false);
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> GetRankBooksAsync(string sectionId, int page,
        CancellationToken ct)
    {
        string[] parts = sectionId.Split(':');
        string type = parts.Length > 1 ? parts[1] : "1";
        string side = parts.Length > 2 ? parts[2] : "10";
        int offset = (Math.Max(1, page) - 1) * 50;

        string url = "https://novel.snssdk.com/api/novel/channel/homepage/rank/rank_list/v2/" +
                     "?aid=13&limit=50&offset=" + offset +
                     "&side_type=" + HttpSourceClient.UrlEncode(side) +
                     "&type=" + HttpSourceClient.UrlEncode(type);
        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(), BaseUrl + "/", ct,
            deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);

        var list = JsonPath.Select(doc.RootElement, "data.result");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.book_list");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.list");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.books");
        return ParseDiscoverBooks(list, decode: true);
    }

    private IReadOnlyList<OnlineBookInfo> ParseDiscoverBooks(IReadOnlyList<JsonElement> list, bool decode)
    {
        var result = new List<OnlineBookInfo>();
        foreach (var item in list)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            string id = JsonPath.GetFirstString(item, "book_id", "bookId", "id");
            string name = JsonPath.GetFirstString(item, "book_name", "bookName", "title");
            if (decode) name = FanqieFont.DecodeList(name);
            if (id.Length == 0 || name.Length == 0) continue;

            string author = JsonPath.GetFirstString(item, "author", "author_name");
            string intro = JsonPath.GetFirstString(item, "abstract", "book_abstract", "intro");
            string last = JsonPath.GetFirstString(item, "last_chapter_title", "lastChapterTitle");
            if (decode)
            {
                author = FanqieFont.DecodeList(author);
                intro = FanqieFont.DecodeList(intro);
                last = FanqieFont.DecodeList(last);
            }

            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = name,
                Author = author,
                Intro = intro,
                WordCount = ContentParser.ParseWordCount(
                    JsonPath.GetFirstString(item, "word_number", "word_count", "wordCount", "words")),
                LastChapter = last,
                Category = JsonPath.GetFirstString(item, "category", "category_name", "complete_category")
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogAsync(string bookId, CancellationToken ct)
    {
        string url = BaseUrl + "/api/reader/directory/detail?bookId=" +
                     HttpSourceClient.UrlEncode(bookId);
        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(), BaseUrl + "/", ct,
            deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        var root = doc.RootElement;

        if (root.TryGetProperty("code", out var code) && code.ToString() is not ("0" or "200"))
            throw new InvalidOperationException("番茄目录接口返回：" + JsonPath.GetFirstString(root, "message", "msg"));

        var groups = JsonPath.Select(root, "data.chapterListWithVolume");
        if (groups.Count == 0) groups = JsonPath.Select(root, "data.chapter_list");
        if (groups.Count == 0) throw new InvalidOperationException("番茄目录为空");

        var chapters = new List<OnlineChapterInfo>();
        int order = 0;
        foreach (var group in groups)
        {
            if (group.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in group.EnumerateArray())
                    AddChapter(item, ref order, chapters);
            }
            else if (group.ValueKind == JsonValueKind.Object)
            {
                var list = JsonPath.Select(group, "chapterList");
                if (list.Count == 0) list = JsonPath.Select(group, "chapter_list");
                if (list.Count == 0)
                    AddChapter(group, ref order, chapters);
                else
                    foreach (var item in list) AddChapter(item, ref order, chapters);
            }
        }

        if (chapters.Count == 0) throw new InvalidOperationException("番茄目录为空");
        return chapters;
    }

    private void AddChapter(JsonElement item, ref int order, List<OnlineChapterInfo> output)
    {
        string id = JsonPath.GetFirstString(item, "itemId", "item_id", "chapterId", "id");
        if (id.Length == 0) return;

        order++;
        int realOrder = JsonPath.GetInt(item, "realChapterOrder");
        string title = FanqieFont.DecodeList(
            JsonPath.GetFirstString(item, "title", "chapterTitle", "name"));
        output.Add(new OnlineChapterInfo
        {
            Id = id,
            Title = title.Length > 0 ? title : $"第 {order} 章",
            Index = realOrder > 0 ? realOrder : order,
            WordCount = ParseInt(JsonPath.GetFirstString(item, "chapterWordNumber", "wordNumber", "word_count")),
            IsVip = JsonPath.GetBool(item, "needPay") || JsonPath.GetBool(item, "isChapterLock")
        });
    }

    public async Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        // Directory isChapterLock marks web-only chapters; the anonymous sidecar may still return
        // complete free text. Free chapters use the lighter web page first to avoid starting sidecar.
        if (_definition.UseSidecar && chapter.IsVip)
            return await SidecarThenWebAsync(bookId, chapter, ct).ConfigureAwait(false);
        return await WebThenSidecarAsync(bookId, chapter, ct).ConfigureAwait(false);
    }

    public async Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, ReaderSession session,
        CancellationToken ct)
    {
        // Member sessions stay on the official web page. Never hand credentials to the sidecar.
        return await GetChapterFromWebAsync(bookId, chapter, ct, session).ConfigureAwait(false);
    }

    private async Task<string> SidecarThenWebAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        string sidecarError = "";
        try
        {
            string text = await FetchSidecarAsync(chapter, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        catch (Exception ex) when (ex is not (ChapterAccessException or OperationCanceledException))
        {
            sidecarError = ex.Message;
        }

        try
        {
            return await GetChapterFromWebAsync(bookId, chapter, ct).ConfigureAwait(false);
        }
        catch (Exception webError) when (webError is not (ChapterAccessException or OperationCanceledException))
        {
            string sidecarDetail = sidecarError.Length > 0
                ? "（sidecar：" + Short(sidecarError) + "）"
                : "";
            throw new InvalidOperationException("番茄正文获取失败：" + Short(webError.Message) + sidecarDetail);
        }
    }

    private async Task<string> WebThenSidecarAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        ChapterAccessException? webAccess = null;
        string webError = "";
        try
        {
            return await GetChapterFromWebAsync(bookId, chapter, ct).ConfigureAwait(false);
        }
        catch (ChapterAccessException ex)
        {
            webAccess = ex;
            if (!_definition.UseSidecar) throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            webError = ex.Message;
            if (!_definition.UseSidecar) throw;
        }

        string sidecarError = "";
        try
        {
            string text = await FetchSidecarAsync(chapter, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text)) return text;
            sidecarError = "正文为空";
        }
        catch (Exception ex) when (ex is not (ChapterAccessException or OperationCanceledException))
        {
            sidecarError = ex.Message;
        }

        if (webAccess != null) throw webAccess;
        string detail = sidecarError.Length > 0 ? "（sidecar：" + Short(sidecarError) + "）" : "";
        throw new InvalidOperationException("番茄正文获取失败：" + Short(webError) + detail);
    }

    private static async Task<string> FetchSidecarAsync(OnlineChapterInfo chapter, CancellationToken ct)
    {
        string text = await SidecarClient.Instance.GetChapterTextAsync(chapter.Id, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("sidecar 返回的正文为空");
        return text;
    }

    private async Task<string> GetChapterFromWebAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct,
        ReaderSession? session = null)
    {
        string url = BaseUrl + "/reader/" + HttpSourceClient.UrlEncode(chapter.Id);
        string referer = BaseUrl + "/page/" + HttpSourceClient.UrlEncode(bookId);
        string html = await HttpSourceClient.GetTextAsync(url, WebDefinition(), referer, ct,
            deadline: LegTimeout, maxAttempts: 2, session: session).ConfigureAwait(false);

        string stateJson = ContentParser.ExtractJsonObject(html, "window.__INITIAL_STATE__") ?? "";
        if (stateJson.Length == 0)
            throw new InvalidOperationException("番茄阅读页结构变化，未找到章节数据");

        stateJson = UndefinedValue.Replace(stateJson, ":null");
        using var doc = JsonDocument.Parse(stateJson);
        var chapterData = JsonPath.Select(doc.RootElement, "reader.chapterData");
        if (chapterData.Count == 0) chapterData = JsonPath.Select(doc.RootElement, "chapterData");
        if (chapterData.Count == 0)
            throw new InvalidOperationException("番茄阅读页未返回本章数据");

        var data = chapterData[0];
        string content = JsonPath.GetString(data, "content");
        bool locked = JsonPath.GetBool(data, "isChapterLock") || JsonPath.GetBool(data, "needPay");
        int words = ParseInt(JsonPath.GetFirstString(data, "chapterWordNumber", "wordNumber"));

        string plain = FanqieFont.DecodeContent(ContentParser.HtmlToText(content));
        if (JsonPath.GetBool(data, "isPreview") || (session == null && locked))
            throw new ChapterAccessException(ChapterAccess.Trial);
        if (string.IsNullOrWhiteSpace(plain))
            throw new ChapterAccessException(ChapterAccess.Incomplete);
        if (FanqieFont.HasPrivateUse(plain))
            throw new ChapterAccessException(ChapterAccess.Incomplete);
        ChapterChecks.Verify(plain, words);

        return plain;
    }

    private SourceDefinition WebDefinition()
    {
        var clone = _definition.Clone();
        clone.Headers["Referer"] = BaseUrl + "/";
        clone.Headers["User-Agent"] = HttpSourceClient.BrowserUserAgent;
        return clone;
    }

    private static int ParseInt(string text)
    {
        return int.TryParse(text, out int value) ? value : 0;
    }

    private static string Short(string message)
    {
        message = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return message.Length > 160 ? message[..160] : message;
    }
}
