using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DocViewer.Core.Online;

/// <summary>
/// 纵横小说。搜索走 search.zongheng.com；目录走 bookapi；正文解析 read.zongheng.com 的
/// div.content，data-prescription=1 表示付费试读，不展示拆字广告。
/// 书库提供免费书库和最新更新两组栏目。
/// </summary>
public sealed class ZonghengSource : IOnlineSource, IDiscoverSource, ISessionChapterSource
{
    private static readonly TimeSpan LegTimeout = TimeSpan.FromSeconds(20);
    private const string WebHost = "https://www.zongheng.com";
    private const string SearchHost = "https://search.zongheng.com";
    private const string BookApiHost = "https://bookapi.zongheng.com";
    private const string ReadHost = "https://read.zongheng.com";

    private static readonly Regex ContentDiv = new(
        @"<div\b[^>]*\bclass\s*=\s*[""'](?:[^""']*\s+)?content(?:\s+[^""']*)?[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly SourceDefinition _definition;

    public ZonghengSource(SourceDefinition definition)
    {
        _definition = definition;
    }

    public SourceDefinition Definition => _definition;
    public string Id => _definition.Id;
    public string Name => _definition.Name;

    public async Task<IReadOnlyList<OnlineBookInfo>> SearchAsync(string keyword, int page, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return Array.Empty<OnlineBookInfo>();

        string url = SearchHost + "/search/book?keyword=" + HttpSourceClient.UrlEncode(keyword.Trim()) +
                     "&sort=null&pageNo=" + Math.Max(1, page) +
                     "&pageNum=20&isFromHuayu=0";
        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(SearchHost + "/"),
            SearchHost + "/", ct).ConfigureAwait(false);

        using var doc = HttpSourceClient.ParseJson(text);
        var books = JsonPath.Select(doc.RootElement, "data.datas.list");
        if (books.Count == 0) books = JsonPath.Select(doc.RootElement, "data.list");
        if (books.Count == 0)
            throw new InvalidOperationException("纵横搜索没有返回书目");

        var result = new List<OnlineBookInfo>();
        foreach (var item in books)
        {
            string id = JsonPath.GetFirstString(item, "bookId", "book_id", "id");
            string name = Clean(JsonPath.GetFirstString(item, "name", "bookName", "title"));
            if (id.Length == 0 || name.Length == 0) continue;

            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = name,
                Author = Clean(JsonPath.GetFirstString(item, "authorName", "author", "pseudonym")),
                Intro = Clean(JsonPath.GetFirstString(item, "description", "intro")),
                WordCount = ContentParser.ParseWordCount(
                    JsonPath.GetFirstString(item, "totalWord", "totalWords", "wordCount")),
                LastChapter = Clean(JsonPath.GetFirstString(item, "chapterName", "latestChapterName",
                    "theNewChapter")),
                Category = Clean(JsonPath.GetFirstString(item, "cateFineName", "categoryName", "keyword"))
            });
        }
        return result;
    }

    public async Task<OnlineBookInfo?> GetBookInfoAsync(string bookId, CancellationToken ct)
    {
        try
        {
            string url = WebHost + "/detail/" + HttpSourceClient.UrlEncode(bookId);
            string html = await HttpSourceClient.GetTextAsync(url, WebDefinition(WebHost + "/"),
                WebHost + "/", ct).ConfigureAwait(false);

            string name = Meta(html, "og:novel:book_name");
            if (name.Length == 0) name = Meta(html, "og:title");
            if (name.Length == 0)
            {
                var title = Regex.Match(html, @"<title[^>]*>(.*?)</title>",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase);
                if (title.Success) name = Clean(title.Groups[1].Value);
            }
            if (name.Length == 0) return null;

            string intro = Clean(ExtractNuxtString(html, "description"));
            if (intro.Length == 0) intro = Clean(Meta(html, "og:description"));

            int wordCount = ContentParser.ParseWordCount(ExtractNuxtNumber(html, "totalWords"));
            if (wordCount == 0)
            {
                var countMatch = Regex.Match(html, @"字数\s*[：:]\s*([0-9][0-9.,]*)");
                if (countMatch.Success)
                    wordCount = ContentParser.ParseWordCount(countMatch.Groups[1].Value);
            }
            if (wordCount == 0)
            {
                var countMatch = Regex.Match(html, @"totalWords[""']?\s*[:=]\s*[""']?(\d+)");
                if (countMatch.Success)
                    wordCount = ContentParser.ParseWordCount(countMatch.Groups[1].Value);
            }

            return new OnlineBookInfo
            {
                SourceId = Id,
                BookId = bookId,
                Name = name,
                Author = Meta(html, "og:novel:author"),
                Intro = intro,
                WordCount = wordCount,
                LastChapter = Meta(html, "og:novel:latest_chapter_name"),
                Category = Meta(html, "og:novel:category")
            };
        }
        catch
        {
            // 详情失败不影响目录；调用方会用 known 或首章标题兜底
            return null;
        }
    }

    public async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogAsync(string bookId, CancellationToken ct)
    {
        string form = "bookId=" + HttpSourceClient.UrlEncode(bookId);
        string text = await HttpSourceClient.PostFormAsync(
            BookApiHost + "/api/chapter/getChapterList", form,
            WebDefinition(WebHost + "/"), WebHost + "/", ct).ConfigureAwait(false);

        using var doc = HttpSourceClient.ParseJson(text);
        var volumes = JsonPath.Select(doc.RootElement, "result.chapterList");
        if (volumes.Count == 0) volumes = JsonPath.Select(doc.RootElement, "chapterList");

        var chapters = new List<OnlineChapterInfo>();
        int order = 0;
        foreach (var volume in volumes)
        {
            var list = JsonPath.Select(volume, "chapterViewList");
            if (list.Count == 0) list = JsonPath.Select(volume, "chapterList");
            if (list.Count == 0)
            {
                AddChapter(volume, ref order, chapters);
                continue;
            }
            foreach (var item in list)
                AddChapter(item, ref order, chapters);
        }

        if (chapters.Count == 0)
            throw new InvalidOperationException("纵横目录为空");
        return chapters;
    }

    private void AddChapter(JsonElement item, ref int order, List<OnlineChapterInfo> output)
    {
        string id = JsonPath.GetFirstString(item, "chapterId", "chapter_id", "id");
        if (id.Length == 0) return;

        order++;
        string title = Clean(JsonPath.GetFirstString(item, "chapterName", "chapter_name", "title"));
        int level = JsonPath.GetInt(item, "level");
        int price = JsonPath.GetInt(item, "price");
        output.Add(new OnlineChapterInfo
        {
            Id = id,
            Title = title.Length > 0 ? title : $"第 {order} 章",
            Index = order,
            WordCount = ContentParser.ParseWordCount(
                JsonPath.GetFirstString(item, "wordNums", "words", "word_count")),
            IsVip = level == 1 || price > 0
        });
    }

    public Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter,
        CancellationToken ct)
    {
        return GetChapterTextCoreAsync(bookId, chapter, null, ct);
    }

    public Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, ReaderSession session,
        CancellationToken ct)
    {
        return GetChapterTextCoreAsync(bookId, chapter, session, ct);
    }

    private async Task<string> GetChapterTextCoreAsync(string bookId, OnlineChapterInfo chapter,
        ReaderSession? session, CancellationToken ct)
    {
        // Catalog price/level is only a hint; the reading page's data-prescription decides access.
        string url = ReadHost + "/chapter/" + HttpSourceClient.UrlEncode(bookId) +
                     "/" + HttpSourceClient.UrlEncode(chapter.Id) + ".html";
        string referer = WebHost + "/detail/" + HttpSourceClient.UrlEncode(bookId);

        Exception? last = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string html = await HttpSourceClient.GetTextAsync(url, WebDefinition(referer), referer, ct,
                deadline: session != null ? LegTimeout : null,
                maxAttempts: session != null ? 2 : 3,
                session: session).ConfigureAwait(false);
            try
            {
                return ParseChapterHtml(html);
            }
            catch (InvalidOperationException ex) when (ex is not ChapterAccessException)
            {
                // 偶发反爬/空页时稍等重试一次；真正改版时第二次仍会抛出
                last = ex;
                if (attempt == 0) await Task.Delay(700, ct).ConfigureAwait(false);
            }
        }

        throw last ?? new InvalidOperationException("纵横正文获取失败");
    }

    /// <summary>解析 read.zongheng.com 章节页；付费试读直接拒绝，不展示拆字广告。</summary>
    internal static string ParseChapterHtml(string html)
    {
        var match = ContentDiv.Match(html);
        if (!match.Success)
            throw new InvalidOperationException("纵横正文页未找到正文区域，页面结构可能已变化");

        bool preview = Regex.IsMatch(match.Value,
                          "data-prescription\\s*=\\s*[\"']?1[\"']?", RegexOptions.IgnoreCase) ||
                      html.Contains("本章节为VIP章节", StringComparison.Ordinal) ||
                      html.Contains("需要订阅才可以继续阅读", StringComparison.Ordinal);
        if (preview)
            throw new ChapterAccessException(ChapterAccess.Trial);

        int start = match.Index + match.Length;
        int end = FindDivEnd(html, start);
        if (end <= start)
            throw new InvalidOperationException("纵横正文区域解析失败");

        string body = ContentParser.HtmlToText(html[start..end]);
        if (string.IsNullOrWhiteSpace(body))
            throw new InvalidOperationException("纵横正文为空");
        return body;
    }

    public Task<IReadOnlyList<DiscoverSection>> GetSectionsAsync(CancellationToken ct)
    {
        IReadOnlyList<DiscoverSection> sections = new[]
        {
            new DiscoverSection { Id = "free", Name = "免费书库" },
            new DiscoverSection { Id = "update", Name = "最新更新", SupportsPaging = false }
        };
        return Task.FromResult(sections);
    }

    public async Task<IReadOnlyList<OnlineBookInfo>> GetSectionBooksAsync(string sectionId, int page,
        CancellationToken ct)
    {
        if (sectionId == "update")
        {
            try
            {
                return await GetUpdateListAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                return await GetFreeStoreAsync(page, serialStatus: 0, ct).ConfigureAwait(false);
            }
        }

        return await GetFreeStoreAsync(page, serialStatus: 9, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> GetFreeStoreAsync(int page, int serialStatus,
        CancellationToken ct)
    {
        string form = "worksTypes=0&bookType=0&subWorksTypes=0&totalWord=0" +
                      "&serialStatus=" + serialStatus +
                      "&vip=0&categoryId=0&categoryPid=0&naodongFilter=0" +
                      "&pageNum=" + Math.Max(1, page) + "&pageSize=20";
        string text = await HttpSourceClient.PostFormAsync(
            WebHost + "/api2/catefine/storeSearch", form,
            WebDefinition(WebHost + "/books"), WebHost + "/books", ct).ConfigureAwait(false);

        using var doc = HttpSourceClient.ParseJson(text);
        var list = JsonPath.Select(doc.RootElement, "result.resultList");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "result.bookList");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.list");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "result");
        return ParseBookList(list);
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> GetUpdateListAsync(CancellationToken ct)
    {
        const string form = "serialStatus=0&cate=0&level=0";
        string text = await HttpSourceClient.PostFormAsync(
            WebHost + "/bookapi/updateList", form,
            WebDefinition(WebHost + "/"), WebHost + "/", ct).ConfigureAwait(false);

        using var doc = HttpSourceClient.ParseJson(text);
        var list = JsonPath.Select(doc.RootElement, "result.resultList");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "result.bookList");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "result.list");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.list");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "data.books");
        if (list.Count == 0) list = JsonPath.Select(doc.RootElement, "result");

        var books = ParseBookList(list);
        if (books.Count == 0)
            throw new InvalidOperationException("纵横最新更新为空");
        return books;
    }

    private IReadOnlyList<OnlineBookInfo> ParseBookList(IReadOnlyList<JsonElement> list)
    {
        var result = new List<OnlineBookInfo>();
        foreach (var item in list)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            string id = JsonPath.GetFirstString(item, "bookId", "book_id", "id");
            string name = Clean(JsonPath.GetFirstString(item, "bookName", "name", "title"));
            if (id.Length == 0 || name.Length == 0) continue;

            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = name,
                Author = Clean(JsonPath.GetFirstString(item, "pseudonym", "authorName", "author")),
                Intro = Clean(JsonPath.GetFirstString(item, "description", "intro")),
                WordCount = ContentParser.ParseWordCount(
                    JsonPath.GetFirstString(item, "number", "totalWords", "totalWord")),
                LastChapter = Clean(JsonPath.GetFirstString(item, "latestChapterName", "theNewChapter",
                    "chapterName")),
                Category = Clean(JsonPath.GetFirstString(item, "cateFineName", "categoryName", "category"))
            });
        }
        return result;
    }

    private SourceDefinition WebDefinition(string referer)
    {
        var clone = _definition.Clone();
        clone.Headers["Referer"] = referer;
        clone.Headers["User-Agent"] = HttpSourceClient.BrowserUserAgent;
        clone.Headers["Accept"] = "application/json, text/plain, */*";
        return clone;
    }

    private static int FindDivEnd(string html, int start)
    {
        int depth = 1;
        int index = start;
        while (index < html.Length)
        {
            int open = html.IndexOf("<div", index, StringComparison.OrdinalIgnoreCase);
            int close = html.IndexOf("</div", index, StringComparison.OrdinalIgnoreCase);
            if (close < 0) return -1;

            if (open >= 0 && open < close)
            {
                depth++;
                index = open + 4;
            }
            else
            {
                depth--;
                if (depth == 0) return close;
                index = close + 5;
            }
        }
        return -1;
    }

    private static string Meta(string html, string key)
    {
        string escaped = Regex.Escape(key);
        var match = Regex.Match(html,
            "<meta[^>]*(?:property|name)\\s*=\\s*[\"']" + escaped +
            "[\"'][^>]*content\\s*=\\s*[\"']([^\"']*)[\"']",
            RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            match = Regex.Match(html,
                "<meta[^>]*content\\s*=\\s*[\"']([^\"']*)[\"'][^>]*(?:property|name)\\s*=\\s*[\"']" +
                escaped + "[\"']",
                RegexOptions.IgnoreCase);
        }
        return match.Success ? Clean(match.Groups[1].Value) : "";
    }

    private static string ExtractNuxtString(string html, string field)
    {
        int index = html.IndexOf(field + ":\"", StringComparison.Ordinal);
        if (index < 0) return "";

        int start = index + field.Length + 2;
        var builder = new StringBuilder();
        bool escaped = false;
        for (int i = start; i < html.Length; i++)
        {
            char c = html[i];
            if (escaped)
            {
                builder.Append(c switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    _ => c
                });
                escaped = false;
                continue;
            }
            if (c == '\\')
            {
                escaped = true;
                continue;
            }
            if (c == '"') break;
            builder.Append(c);
        }
        return builder.ToString();
    }

    private static string ExtractNuxtNumber(string html, string field)
    {
        var match = Regex.Match(html, "(?:^|[,{])" + Regex.Escape(field) + @":(\d+)");
        return match.Success ? match.Groups[1].Value : "";
    }

    private static string Clean(string text)
    {
        return ContentParser.RemoveTags(text);
    }
}
