using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DocViewer.Core.Online;

/// <summary>
/// 起点中文网。搜索、详情、目录和免费正文走官方网页/SSR 数据；
/// 会员/已购章节只读登录账号在官方页面本来可见的内容，不实现站点字体或加密脚本。
/// </summary>
public sealed class QidianSource : IOnlineSource, IDiscoverSource, ISessionChapterSource
{
    private static readonly TimeSpan LegTimeout = TimeSpan.FromSeconds(20);
    private const string WebHost = "https://www.qidian.com";
    private const string BookHost = "https://book.qidian.com";
    private const string MobileHost = "https://m.qidian.com";
    private const string VipReaderHost = "https://vipreader.qidian.com";
    private const string MobileUserAgent =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 " +
        "(KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1";

    private static readonly (string Id, string Name, string Url)[] Sections =
    {
        ("yuepiao", "月票榜", WebHost + "/rank/yuepiao/"),
        ("hotsales", "畅销榜", WebHost + "/rank/hotsales/"),
        ("readindex", "阅读指数榜", WebHost + "/rank/readindex/")
    };

    private static readonly Regex BookAnchor = new(
        @"<a\b[^>]*\bhref\s*=\s*[""'](?<href>[^""']*?/(?:book|info|chapter)/(?<id>\d+)(?:\.html)?[^""']*)[""'][^>]*>(?<text>.*?)</a>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Heading = new(
        @"<h[234]\b[^>]*>(?<text>.*?)</h[234]>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Paragraph = new(
        @"<p\b[^>]*>(?<text>.*?)</p>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WordCountText = new(
        @"[0-9]+(?:\.[0-9]+)?\s*(?:万|亿)?字",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ChapterLink = new(
        @"<a\b[^>]*\bhref\s*=\s*[""'](?<href>[^""']*?/chapter/(?<book>\d+)/(?<chapter>\d+)[^""']*)[""'][^>]*>(?<title>.*?)</a>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PageContextScript = new(
        @"<script[^>]*\bid\s*=\s*[""'](?:vite-plugin-ssr_pageContext|__NEXT_DATA__|__NUXT_DATA__)[""'][^>]*>(?<json>.*?)</script>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly SourceDefinition _definition;
    private readonly SemaphoreSlim _csrfGate = new(1, 1);
    private string _csrfToken = "";

    public QidianSource(SourceDefinition definition)
    {
        _definition = definition;
    }

    public SourceDefinition Definition => _definition;
    public string Id => _definition.Id;
    public string Name => _definition.Name;

    public async Task<IReadOnlyList<OnlineBookInfo>> SearchAsync(string keyword, int page, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return Array.Empty<OnlineBookInfo>();

        string encoded = HttpSourceClient.UrlEncode(keyword.Trim());
        int pageNo = Math.Max(1, page);
        var candidates = new (string Url, string Referer, bool Mobile)[]
        {
            (MobileHost + "/soushu/" + encoded + ".html?pageNum=" + pageNo, MobileHost + "/", true),
            (WebHost + "/so/" + encoded + ".html" + (pageNo > 1 ? "?page=" + pageNo : ""), WebHost + "/", false)
        };

        Exception? last = null;
        foreach (var candidate in candidates)
        {
            try
            {
                string html = await GetTextAsync(candidate.Url, candidate.Referer, candidate.Mobile, json: false,
                    session: null, ct, maxAttempts: 2).ConfigureAwait(false);
                var books = ParseBookCards(html);
                if (books.Count > 0) return books;
                last = new InvalidOperationException("起点搜索没有返回书目");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
            }
        }

        throw last ?? new InvalidOperationException("起点搜索失败");
    }

    public async Task<OnlineBookInfo?> GetBookInfoAsync(string bookId, CancellationToken ct)
    {
        string id = bookId.Trim();
        if (id.Length == 0) return null;

        var candidates = new (string Url, string Referer, bool Mobile)[]
        {
            (MobileHost + "/book/" + HttpSourceClient.UrlEncode(id) + ".html", MobileHost + "/", true),
            (WebHost + "/book/" + HttpSourceClient.UrlEncode(id) + "/", WebHost + "/", false)
        };

        foreach (var candidate in candidates)
        {
            try
            {
                string html = await GetTextAsync(candidate.Url, candidate.Referer, candidate.Mobile, json: false,
                    session: null, ct, maxAttempts: 2).ConfigureAwait(false);
                var info = ParseBookInfoHtml(html, id);
                if (info != null && info.Name.Length > 0) return info;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 详情失败不阻塞目录，调用方会用搜索结果或首章标题兜底。
            }
        }
        return null;
    }

    public async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogAsync(string bookId, CancellationToken ct)
    {
        string id = bookId.Trim();
        Exception? last = null;

        string token = await GetCsrfTokenAsync(id, ct).ConfigureAwait(false);
        foreach (string host in new[] { VipReaderHost, BookHost })
        {
            try
            {
                return await GetCatalogFromApiAsync(host, id, token, null, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
            }
        }

        // 页面下发的 CSRF 可能过期；清掉缓存再取一次，仍失败就走移动目录页。
        if (token.Length > 0)
        {
            _csrfToken = "";
            token = await GetCsrfTokenAsync(id, ct).ConfigureAwait(false);
            if (token.Length > 0)
            {
                foreach (string host in new[] { VipReaderHost, BookHost })
                {
                    try
                    {
                        return await GetCatalogFromApiAsync(host, id, token, null, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        last = ex;
                    }
                }
            }
        }

        try
        {
            return await GetCatalogFromMobileAsync(id, null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            last = ex;
        }

        throw last ?? new InvalidOperationException("起点目录获取失败");
    }

    public Task<IReadOnlyList<DiscoverSection>> GetSectionsAsync(CancellationToken ct)
    {
        IReadOnlyList<DiscoverSection> sections = Sections
            .Select(section => new DiscoverSection
            {
                Id = section.Id,
                Name = section.Name,
                SupportsPaging = false
            })
            .ToList();
        return Task.FromResult(sections);
    }

    public async Task<IReadOnlyList<OnlineBookInfo>> GetSectionBooksAsync(string sectionId, int page,
        CancellationToken ct)
    {
        var section = Sections.FirstOrDefault(item =>
            item.Id.Equals(sectionId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(section.Id))
            throw new InvalidOperationException("起点没有这个书库栏目：" + sectionId);
        if (page > 1) return Array.Empty<OnlineBookInfo>();

        string html = await GetTextAsync(section.Url, WebHost + "/rank/", mobile: false, json: false, session: null,
            ct, maxAttempts: 2).ConfigureAwait(false);
        var books = ParseBookCards(html);
        if (books.Count == 0)
            throw new InvalidOperationException("起点" + section.Name + "没有返回书目");
        return books;
    }

    public Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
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
        var candidates = BuildChapterCandidates(bookId, chapter);
        Exception? last = null;
        bool needsRender = false;

        foreach (var candidate in candidates)
        {
            if (needsRender) break;
            string html = null!;
            try
            {
                html = await GetTextAsync(candidate.Url, candidate.Referer, candidate.Mobile, json: false,
                    session: session, ct, maxAttempts: 2).ConfigureAwait(false);
                var result = ParseChapterHtml(html, chapter, session != null);
                switch (result.Kind)
                {
                    case ChapterParseKind.Text:
                        return result.Text;
                    case ChapterParseKind.NeedsRender:
                        if (session != null)
                        {
                            needsRender = true;
                            break;
                        }
                        throw new ChapterAccessException(ChapterAccess.Trial);
                    case ChapterParseKind.Locked:
                        if (session != null)
                        {
                            needsRender = true;
                            break;
                        }
                        throw new ChapterAccessException(ChapterAccess.Trial);
                    case ChapterParseKind.LoginRequired:
                        throw new ChapterAccessException(ChapterAccess.SignInRequired);
                }
            }
            catch (ChapterAccessException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        if (session != null && needsRender)
        {
            try
            {
                string rendered = await QidianWebReader.Instance.ReadAsync(
                    candidates.Select(candidate => candidate.Url).ToList(), session, chapter.WordCount, ct)
                    .ConfigureAwait(false);
                string text = EvaluateRenderedText(rendered, chapter);
                return text;
            }
            catch (ChapterAccessException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("起点官方页面读取失败：" + ex.Message, ex);
            }
        }

        throw last ?? new InvalidOperationException("起点正文获取失败");
    }

    private static string EvaluateRenderedText(string visibleText, OnlineChapterInfo chapter)
    {
        if (string.IsNullOrWhiteSpace(visibleText))
            throw new ChapterAccessException(ChapterAccess.Incomplete);

        bool paywall = HasPaywallText(visibleText);
        string text = CleanChapterText(visibleText);
        if (paywall && text.Length < 500)
            throw new ChapterAccessException(ChapterAccess.Denied);
        if (text.Length < 20 || text.Contains('\uFFFD') || ContentParser.ContainsPrivateUse(text))
            throw new ChapterAccessException(ChapterAccess.Incomplete);

        try
        {
            ChapterChecks.Verify(text, chapter.WordCount);
        }
        catch (ChapterAccessException ex) when (ex.Status == ChapterAccess.Trial)
        {
            // 已登录账号的官方页面若只给出试读，按无权阅读处理，不展示片段。
            throw new ChapterAccessException(ChapterAccess.Denied);
        }

        return text;
    }

    private static (string Url, string Referer, bool Mobile)[] BuildChapterCandidates(string bookId,
        OnlineChapterInfo chapter)
    {
        string bid = HttpSourceClient.UrlEncode(bookId.Trim());
        string cid = HttpSourceClient.UrlEncode(chapter.Id.Trim());
        string referer = WebHost + "/book/" + bid + "/";
        string mobileReferer = MobileHost + "/book/" + bid + "/";

        return new[]
        {
            (WebHost + "/chapter/" + bid + "/" + cid + "/", referer, false),
            (VipReaderHost + "/chapter/" + bid + "/" + cid + "/", referer, false),
            (MobileHost + "/chapter/" + bid + "/" + cid + "/", mobileReferer, true)
        };
    }

    private Task<string> GetTextAsync(string url, string referer, bool mobile, bool json,
        ReaderSession? session, CancellationToken ct, int maxAttempts)
    {
        return HttpSourceClient.GetTextAsync(url, WebDefinition(referer, mobile, json), referer, ct,
            deadline: LegTimeout, maxAttempts: maxAttempts, session: session);
    }

    private SourceDefinition WebDefinition(string referer, bool mobile = false, bool json = false)
    {
        var clone = _definition.Clone();
        clone.Headers["Referer"] = referer;
        clone.Headers["User-Agent"] = mobile ? MobileUserAgent : HttpSourceClient.BrowserUserAgent;
        clone.Headers["Accept"] = json
            ? "application/json, text/javascript, */*; q=0.01"
            : "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
        if (json) clone.Headers["X-Requested-With"] = "XMLHttpRequest";
        return clone;
    }

    private async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogFromApiAsync(string host, string bookId,
        string token, ReaderSession? session, CancellationToken ct)
    {
        string url = host + "/ajax/book/category?bookId=" + HttpSourceClient.UrlEncode(bookId);
        if (token.Length > 0) url += "&_csrfToken=" + HttpSourceClient.UrlEncode(token);
        string referer = WebHost + "/book/" + HttpSourceClient.UrlEncode(bookId) + "/";

        string text = await GetTextAsync(url, referer, mobile: false, json: true, session: session, ct,
            maxAttempts: 1).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        var root = doc.RootElement;
        if (root.TryGetProperty("code", out var codeElement))
        {
            int code = 0;
            if (codeElement.ValueKind == JsonValueKind.Number) codeElement.TryGetInt32(out code);
            else if (codeElement.ValueKind == JsonValueKind.String)
                int.TryParse(codeElement.GetString(), out code);
            if (code != 0) throw new InvalidOperationException("起点目录接口返回错误");
        }

        IReadOnlyList<JsonElement> volumes = JsonPath.Select(root, "data.vs");
        if (volumes.Count == 0)
        {
            var found = FindArrayByProperty(root, "vs");
            if (found is { } array) volumes = array.EnumerateArray().ToList();
        }

        var chapters = ParseCatalogVolumes(volumes);
        if (chapters.Count == 0) throw new InvalidOperationException("起点目录接口没有返回章节");
        return chapters;
    }

    private async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogFromMobileAsync(string bookId,
        ReaderSession? session, CancellationToken ct)
    {
        string referer = MobileHost + "/book/" + HttpSourceClient.UrlEncode(bookId) + "/";
        string url = referer + "catalog/";
        string html = await GetTextAsync(url, referer, mobile: true, json: false, session: session, ct,
            maxAttempts: 2).ConfigureAwait(false);

        using (var doc = TryReadPageContext(html))
        {
            if (doc != null)
            {
                var found = FindArrayByProperty(doc.RootElement, "vs");
                if (found is { } array)
                {
                    var chapters = ParseCatalogVolumes(array.EnumerateArray().ToList());
                    if (chapters.Count > 0) return chapters;
                }
            }
        }

        var fallback = ParseCatalogFromHtml(html, bookId);
        if (fallback.Count == 0) throw new InvalidOperationException("起点目录为空");
        return fallback;
    }

    private static List<OnlineChapterInfo> ParseCatalogVolumes(IEnumerable<JsonElement> volumes)
    {
        var result = new List<OnlineChapterInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int order = 0;

        foreach (var volume in volumes)
        {
            if (volume.ValueKind != JsonValueKind.Object) continue;
            bool volumeVip = JsonPath.GetBool(volume, "isVip") ||
                             JsonPath.GetString(volume, "vN").Contains("VIP", StringComparison.OrdinalIgnoreCase);

            if (!volume.TryGetProperty("cs", out var chapterArray) ||
                chapterArray.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var item in chapterArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string id = JsonPath.GetFirstString(item, "id", "chapterId", "cId", "chapter_id");
                if (id.Length == 0 || !seen.Add(id)) continue;

                order++;
                string title = Clean(JsonPath.GetFirstString(item, "cN", "chapterName", "name", "title"));
                int words = JsonPath.GetInt(item, "cnt");
                if (words == 0)
                    words = ContentParser.ParseWordCount(
                        JsonPath.GetFirstString(item, "wordCount", "words", "word_count"));

                string sS = JsonPath.GetString(item, "sS");
                bool vip = sS.Length > 0
                    ? !sS.Equals("1", StringComparison.OrdinalIgnoreCase)
                    : JsonPath.GetBool(item, "isVip") || JsonPath.GetBool(item, "needSubscribe") ||
                      JsonPath.GetBool(item, "isLock") || volumeVip;

                result.Add(new OnlineChapterInfo
                {
                    Id = id,
                    Title = title.Length > 0 ? title : $"第 {order} 章",
                    Index = order,
                    WordCount = words,
                    IsVip = vip
                });
            }
        }
        return result;
    }

    private static List<OnlineChapterInfo> ParseCatalogFromHtml(string html, string bookId)
    {
        var result = new List<OnlineChapterInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int order = 0;

        foreach (Match match in ChapterLink.Matches(html))
        {
            string linkBook = match.Groups["book"].Value;
            if (!linkBook.Equals(bookId, StringComparison.OrdinalIgnoreCase)) continue;
            string id = match.Groups["chapter"].Value;
            if (id.Length == 0 || !seen.Add(id)) continue;

            string title = Clean(match.Groups["title"].Value);
            if (title.Length == 0) continue;
            string block = match.Value;
            bool vip = Regex.IsMatch(block, "unPay|isLock|vip|订阅|VIP", RegexOptions.IgnoreCase) &&
                       !Regex.IsMatch(block, "免费", RegexOptions.IgnoreCase);

            order++;
            result.Add(new OnlineChapterInfo
            {
                Id = id,
                Title = title,
                Index = order,
                WordCount = 0,
                IsVip = vip
            });
        }
        return result;
    }

    private async Task<string> GetCsrfTokenAsync(string bookId, CancellationToken ct)
    {
        if (_csrfToken.Length > 0) return _csrfToken;
        await _csrfGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_csrfToken.Length > 0) return _csrfToken;

            string url = WebHost + "/book/" + HttpSourceClient.UrlEncode(bookId) + "/";
            var cookies = new CookieContainer();
            using var handler = new SocketsHttpHandler
            {
                CookieContainer = cookies,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", HttpSourceClient.BrowserUserAgent);
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
            request.Headers.TryAddWithoutValidation("Referer", WebHost + "/");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return "";

            string token = ReadCsrfCookie(cookies);
            if (token.Length == 0)
            {
                string html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                token = ExtractCsrfToken(html);
            }
            _csrfToken = token;
            return token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "";
        }
        finally
        {
            _csrfGate.Release();
        }
    }

    private static string ReadCsrfCookie(CookieContainer cookies)
    {
        foreach (string host in new[] { WebHost, BookHost })
        {
            try
            {
                var value = cookies.GetCookies(new Uri(host + "/"))
                    .FirstOrDefault(cookie => cookie.Name == "_csrfToken");
                if (value != null && !string.IsNullOrWhiteSpace(value.Value)) return value.Value;
            }
            catch
            {
                // 尝试下一个域名。
            }
        }
        return "";
    }

    private static string ExtractCsrfToken(string html)
    {
        string[] patterns =
        {
            @"<meta[^>]*name\s*=\s*[""']_?csrf[-_]?token[""'][^>]*content\s*=\s*[""'](?<token>[^""']+)[""']",
            @"<meta[^>]*content\s*=\s*[""'](?<token>[^""']+)[""'][^>]*name\s*=\s*[""']_?csrf[-_]?token[""']",
            @"_csrfToken\s*[:=]\s*[""'](?<token>[^""']+)[""']"
        };
        foreach (string pattern in patterns)
        {
            var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
            if (match.Success && match.Groups["token"].Value.Length > 0)
                return match.Groups["token"].Value;
        }
        return "";
    }

    private static OnlineBookInfo? ParseBookInfoHtml(string html, string bookId)
    {
        var info = new OnlineBookInfo { SourceId = "", BookId = bookId };
        using (var doc = TryReadPageContext(html))
        {
            if (doc != null)
            {
                var wrapper = FindObject(doc.RootElement,
                    node => node.TryGetProperty("bookInfo", out var value) && value.ValueKind == JsonValueKind.Object);
                if (wrapper is { } foundWrapper && foundWrapper.TryGetProperty("bookInfo", out var book))
                    FillBookInfoFromJson(info, book);
                else
                {
                    var bookObject = FindObject(doc.RootElement, node =>
                    {
                        if (node.ValueKind != JsonValueKind.Object) return false;
                        string id = JsonPath.GetFirstString(node, "bookId", "book_id", "id");
                        return id.Equals(bookId, StringComparison.OrdinalIgnoreCase) &&
                               JsonPath.GetFirstString(node, "bookName", "name", "title").Length > 0;
                    });
                    if (bookObject is { } obj) FillBookInfoFromJson(info, obj);
                }
            }
        }

        string metaName = Meta(html, "og:novel:book_name");
        if (metaName.Length == 0) metaName = CleanBookTitle(Meta(html, "og:title"));
        info.Name = FirstNonEmpty(info.Name, metaName,
            ExtractClassText(html, "detail__header-detail__title"));

        string metaAuthor = Meta(html, "og:novel:author");
        info.Author = FirstNonEmpty(info.Author, CleanAuthor(metaAuthor),
            CleanAuthor(ExtractClassText(html, "detail__header-detail__author")),
            CleanAuthor(ExtractClassText(html, "book-info-author")));

        string metaIntro = Meta(html, "og:description");
        if (metaIntro.Length == 0) metaIntro = Meta(html, "description");
        info.Intro = FirstNonEmpty(info.Intro, metaIntro,
            ExtractClassText(html, "book-intro"),
            ExtractClassText(html, "intro"));

        string metaCategory = Meta(html, "og:novel:category");
        info.Category = FirstNonEmpty(info.Category, metaCategory,
            ExtractClassText(html, "detail__header-detail__category"));

        string metaLast = Meta(html, "og:novel:latest_chapter_name");
        info.LastChapter = FirstNonEmpty(info.LastChapter, metaLast);

        if (info.WordCount == 0)
        {
            string line = ExtractClassText(html, "detail__header-detail__line");
            var count = WordCountText.Match(line);
            if (!count.Success) count = WordCountText.Match(html);
            if (count.Success) info.WordCount = ContentParser.ParseWordCount(count.Value);
        }

        info.SourceId = "qidian";
        return info.Name.Length > 0 ? info : null;
    }

    private static void FillBookInfoFromJson(OnlineBookInfo info, JsonElement book)
    {
        info.Name = FirstNonEmpty(info.Name,
            Clean(JsonPath.GetFirstString(book, "bookName", "book_name", "name", "title")));
        info.Author = FirstNonEmpty(info.Author,
            CleanAuthor(JsonPath.GetFirstString(book, "authorName", "author_name", "author", "penName")));
        info.Intro = FirstNonEmpty(info.Intro,
            Clean(JsonPath.GetFirstString(book, "desc", "description", "intro", "summary")));
        info.Category = FirstNonEmpty(info.Category,
            Clean(JsonPath.GetFirstString(book, "categoryName", "category_name", "category", "cateName")));
        info.LastChapter = FirstNonEmpty(info.LastChapter,
            Clean(JsonPath.GetFirstString(book, "latestChapterName", "latest_chapter_name", "lastChapterName",
                "chapterName")));

        if (info.WordCount == 0)
        {
            int number = JsonPath.GetInt(book, "wordCount");
            if (number == 0) number = JsonPath.GetInt(book, "totalWords");
            if (number == 0) number = JsonPath.GetInt(book, "number");
            if (number == 0)
                number = ContentParser.ParseWordCount(
                    JsonPath.GetFirstString(book, "wordCount", "totalWords", "words"));
            info.WordCount = number;
        }
    }

    private static List<OnlineBookInfo> ParseBookCards(string html)
    {
        var results = new List<OnlineBookInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var blocks = ExtractBlocks(html, "y-list__item", "res-book-item", "book-mid-info");
        if (blocks.Count > 0)
        {
            foreach (string block in blocks)
            {
                var book = ParseBookBlock(block, null);
                if (book != null && seen.Add(book.BookId)) results.Add(book);
            }
        }

        if (results.Count == 0)
        {
            var matches = BookAnchor.Matches(html);
            for (int i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                string id = match.Groups["id"].Value;
                if (id.Length == 0 || seen.Contains(id)) continue;
                int start = match.Index;
                int end = i + 1 < matches.Count ? matches[i + 1].Index : Math.Min(html.Length, start + 2400);
                if (end <= start) continue;
                var book = ParseBookBlock(html[start..end], id);
                if (book != null && seen.Add(book.BookId)) results.Add(book);
            }
        }
        return results;
    }

    private static OnlineBookInfo? ParseBookBlock(string block, string? forcedId)
    {
        string id = forcedId ?? ExtractBookId(block);
        if (id.Length == 0) return null;

        string title = Clean(ExtractHeading(block));
        if (title.Length == 0)
        {
            var anchor = BookAnchor.Match(block);
            if (anchor.Success && anchor.Groups["id"].Value.Equals(id, StringComparison.OrdinalIgnoreCase))
                title = Clean(anchor.Groups["text"].Value);
        }
        if (title.Length == 0) title = Clean(JsonField(block, "bookName", "book_name", "name", "title"));
        if (title.Length == 0) return null;

        string author = CleanAuthor(JsonField(block, "authorName", "author_name", "author"));
        if (author.Length == 0)
            author = CleanAuthor(ExtractClassText(block, "author", "Author"));
        if (author.Length == 0)
        {
            var authorMatch = Regex.Match(block, @"作者\s*[:：]\s*(?<name>[^<\s|，,]{2,24})");
            if (authorMatch.Success) author = authorMatch.Groups["name"].Value.Trim();
        }

        string intro = Clean(JsonField(block, "desc", "description", "intro"));
        if (intro.Length == 0) intro = Clean(ExtractClassText(block, "Desc", "desc", "intro", "description"));

        int words = 0;
        var count = WordCountText.Match(block);
        if (count.Success) words = ContentParser.ParseWordCount(count.Value);
        if (words == 0)
        {
            string number = JsonField(block, "wordCount", "totalWords", "number", "words");
            if (number.Length > 0) words = ContentParser.ParseWordCount(number);
        }

        string category = Clean(JsonField(block, "categoryName", "category_name", "category", "cateName"));
        if (category.Length == 0) category = ExtractCategory(block);

        string lastChapter = Clean(JsonField(block, "latestChapterName", "latest_chapter_name", "lastChapterName",
            "chapterName"));
        if (lastChapter.Length == 0) lastChapter = ExtractLastChapter(block);

        return new OnlineBookInfo
        {
            SourceId = "qidian",
            BookId = id,
            Name = title,
            Author = author,
            Intro = intro,
            WordCount = words,
            LastChapter = lastChapter,
            Category = category
        };
    }

    private static string ExtractBookId(string block)
    {
        var match = Regex.Match(block,
            @"(?:data-bid|data-book-id|bookId|book_id)\s*=\s*[""']?(?<id>\d+)", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups["id"].Value;
        match = Regex.Match(block, @"/(?:book|info)/(?<id>\d+)(?:\.html)?(?:[/""'?#]|$)", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups["id"].Value;
        match = Regex.Match(block, @"/chapter/(?<id>\d+)(?:/\d+)?", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups["id"].Value;
        return "";
    }

    private static string ExtractHeading(string block)
    {
        var match = Heading.Match(block);
        return match.Success ? Clean(match.Groups["text"].Value) : "";
    }

    private static string ExtractCategory(string block)
    {
        var paragraphs = Paragraph.Matches(block);
        foreach (Match paragraph in paragraphs)
        {
            string text = Clean(paragraph.Groups["text"].Value);
            if (text.Length == 0 || text.Length > 14) continue;
            if (text.Contains('字') || text.Contains("连载") || text.Contains("完本") ||
                text.Contains("签约") || text.Contains("VIP") || text.Contains("作者") ||
                text.Contains("最新")) continue;
            return text;
        }
        return "";
    }

    private static string ExtractLastChapter(string block)
    {
        string text = Clean(ExtractClassText(block, "update", "latest", "newChapter"));
        if (text.Length > 60) text = text[..60];
        text = Regex.Replace(text, @"^(最新更新|最新章节|更新至)\s*[:：]?\s*", "");
        return text;
    }

    private static string ExtractClassText(string html, params string[] classParts)
    {
        string inner = ExtractClassInnerHtml(html, classParts);
        return inner.Length > 0 ? Clean(inner) : "";
    }

    private static string ExtractClassInnerHtml(string html, params string[] classParts)
    {
        foreach (string part in classParts)
        {
            string escaped = Regex.Escape(part);
            var match = Regex.Match(html,
                @"<(?<tag>[a-zA-Z0-9]+)\b[^>]*\bclass\s*=\s*[""'][^""']*" + escaped +
                @"[^""']*[""'][^>]*>(?<inner>.*?)</\k<tag>>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (match.Success) return match.Groups["inner"].Value;
        }
        return "";
    }

    private static List<string> ExtractBlocks(string html, params string[] markers)
    {
        foreach (string marker in markers)
        {
            var indexes = new List<int>();
            int pos = 0;
            while (pos < html.Length)
            {
                int index = html.IndexOf(marker, pos, StringComparison.OrdinalIgnoreCase);
                if (index < 0) break;
                indexes.Add(index);
                pos = index + marker.Length;
            }
            if (indexes.Count == 0) continue;

            var blocks = new List<string>();
            for (int i = 0; i < indexes.Count; i++)
            {
                int start = html.LastIndexOf('<', indexes[i]);
                if (start < 0) start = indexes[i];
                int end = i + 1 < indexes.Count
                    ? Math.Max(indexes[i], html.LastIndexOf('<', indexes[i + 1]))
                    : Math.Min(html.Length, start + 12000);
                if (end > start) blocks.Add(html[start..end]);
            }
            if (blocks.Count > 4) return blocks;
            if (blocks.Count > 0) return blocks;
        }
        return new List<string>();
    }

    private enum ChapterParseKind
    {
        Text,
        NeedsRender,
        Locked,
        LoginRequired
    }

    private sealed class ChapterParseResult
    {
        public ChapterParseKind Kind { get; init; }
        public string Text { get; init; } = "";
    }

    private static ChapterParseResult ParseChapterHtml(string html, OnlineChapterInfo chapter, bool signedIn)
    {
        if (string.IsNullOrWhiteSpace(html)) throw new InvalidOperationException("起点正文页为空");

        string raw = ExtractChapterBodyRaw(html);
        string cleaned = CleanChapterText(raw);
        bool loginRequired = HasLoginText(raw) ||
                             (cleaned.Length == 0 && HasLoginText(ContentParser.HtmlToText(html)));
        bool paywallText = HasPaywallText(raw);
        bool lockedHtml = IsLockedHtml(html);
        bool protectedPage = ReadFlag(html, "fEnS") != 0 || ReadFlag(html, "cES") != 0 ||
                             ContentParser.ContainsPrivateUse(cleaned);
        bool errorPage = IsErrorPage(html) && !HasChapterContentSelector(html);

        if (errorPage && !loginRequired && !paywallText && !lockedHtml)
            throw new InvalidOperationException("起点返回了错误页面或验证页面，请稍后重试");

        if (cleaned.Length > 0)
        {
            if (loginRequired && cleaned.Length < 200)
                return new ChapterParseResult { Kind = ChapterParseKind.LoginRequired };

            if ((paywallText && cleaned.Length < 500) ||
                (lockedHtml && cleaned.Length < 400) ||
                ContentParser.ContainsPrivateUse(cleaned))
            {
                if (loginRequired && !paywallText && !protectedPage)
                    return new ChapterParseResult { Kind = ChapterParseKind.LoginRequired };
                if (signedIn && protectedPage)
                    return new ChapterParseResult { Kind = ChapterParseKind.NeedsRender };
                return new ChapterParseResult { Kind = ChapterParseKind.Locked };
            }

            if (protectedPage)
                return new ChapterParseResult { Kind = ChapterParseKind.NeedsRender };

            if (chapter.WordCount >= 600 && cleaned.Length < chapter.WordCount * 0.6)
            {
                return new ChapterParseResult
                {
                    Kind = signedIn ? ChapterParseKind.NeedsRender : ChapterParseKind.Locked
                };
            }

            return new ChapterParseResult { Kind = ChapterParseKind.Text, Text = cleaned };
        }

        if (loginRequired)
            return new ChapterParseResult { Kind = ChapterParseKind.LoginRequired };
        if (paywallText || lockedHtml)
            return new ChapterParseResult { Kind = ChapterParseKind.Locked };
        if (IsProbePage(html))
            throw new InvalidOperationException("起点返回了验证页面，请稍后重试");
        if (protectedPage || signedIn)
            return new ChapterParseResult { Kind = ChapterParseKind.NeedsRender };

        throw new InvalidOperationException("起点正文页未找到正文区域，页面结构可能已变化");
    }

    private static string ExtractChapterBodyRaw(string html)
    {
        string[] patterns =
        {
            @"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\b(?:read-content|j_readContent)\b[^""']*[""'][^>]*>",
            @"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\bcontent-wrap\b[^""']*[""'][^>]*>",
            @"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\bcontent-text\b[^""']*[""'][^>]*>"
        };
        foreach (string pattern in patterns)
        {
            var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
            if (!match.Success) continue;
            int start = match.Index + match.Length;
            int end = FindDivEnd(html, start);
            if (end <= start) continue;
            string text = ContentParser.HtmlToText(html[start..end]);
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }

        var main = Regex.Match(html, @"<main\b[^>]*>(?<body>.*?)</main>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return main.Success ? ContentParser.HtmlToText(main.Groups["body"].Value) : "";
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

    internal static string CleanChapterText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lines = new List<string>();
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = ContentParser.CleanLine(raw);
            if (line.Length == 0 || IsUiLine(line)) continue;
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    private static bool IsUiLine(string line)
    {
        if (line.Length <= 12 && Regex.IsMatch(line,
                @"^(上一章|下一章|目录|章节目录|加入书架|投推荐票|返回书页|开始阅读|订阅|收藏|分享|推荐|投票|报错|夜间|日间|字体|设置|本章说|查看全部|评论|登录|注册)$",
                RegexOptions.IgnoreCase))
            return true;
        if (line.Length <= 5 && Regex.IsMatch(line, @"^\d{1,5}$")) return true;
        if (line.StartsWith("本章说", StringComparison.Ordinal) && line.Length <= 10) return true;
        if (line.StartsWith("订阅本章", StringComparison.Ordinal) && line.Length <= 24) return true;
        if (line.StartsWith("需要订阅", StringComparison.Ordinal) && line.Length <= 24) return true;
        return false;
    }

    internal static bool HasPaywallText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] markers =
        {
            "需要订阅才可以继续阅读", "订阅本章", "开通会员阅读全文", "本章为VIP章节",
            "本章为试读章节", "试读结束", "请登录后阅读", "登录后阅读", "购买本章"
        };
        return markers.Any(marker => text.Contains(marker, StringComparison.Ordinal));
    }

    internal static bool HasLoginText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] markers = { "请登录后阅读", "登录后阅读", "请先登录", "登录后继续" };
        return markers.Any(marker => text.Contains(marker, StringComparison.Ordinal));
    }

    private static bool IsLockedHtml(string html)
    {
        return Regex.IsMatch(html,
            @"vip-limit-wrap|需要订阅才可以继续阅读|本章为VIP章节|订阅本章\s*[:：]?\s*\d",
            RegexOptions.IgnoreCase);
    }

    private static bool IsProbePage(string html)
    {
        return html.Contains("/C2WF946J0/probe.js", StringComparison.Ordinal) ||
               html.Contains("var buid = \"ffffffff", StringComparison.Ordinal);
    }

    private static bool HasChapterContentSelector(string html)
    {
        return Regex.IsMatch(html,
            @"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\b(?:read-content|j_readContent|content-wrap|content-text)\b",
            RegexOptions.IgnoreCase);
    }

    private static bool IsErrorPage(string html)
    {
        var title = Regex.Match(html, @"<title[^>]*>(?<text>.*?)</title>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string text = title.Success ? Clean(title.Groups["text"].Value) : "";
        return Regex.IsMatch(text,
            @"404\s*(?:页面|错误|Not\s*Found)|页面不存在|找不到页面|访问异常|安全验证|验证码|请登录|用户登录|系统错误|出错了",
            RegexOptions.IgnoreCase);
    }

    private static int ReadFlag(string html, string name)
    {
        var match = Regex.Match(html,
            @"(?:^|[^A-Za-z0-9_])[""']?" + Regex.Escape(name) + @"[""']?\s*[:=]\s*[""']?(?<value>\d+)",
            RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["value"].Value, out int value) ? value : 0;
    }

    private static JsonDocument? TryReadPageContext(string html)
    {
        var match = PageContextScript.Match(html);
        if (!match.Success) return null;
        string json = WebUtility.HtmlDecode(match.Groups["json"].Value).Trim();
        if (json.Length == 0 || (json[0] != '{' && json[0] != '[')) return null;
        try
        {
            return JsonDocument.Parse(json);
        }
        catch
        {
            return null;
        }
    }

    private static JsonElement? FindObject(JsonElement node, Func<JsonElement, bool> predicate, int depth = 0)
    {
        if (depth > 14) return null;
        if (node.ValueKind == JsonValueKind.Object)
        {
            if (predicate(node)) return node;
            foreach (var property in node.EnumerateObject())
            {
                var found = FindObject(property.Value, predicate, depth + 1);
                if (found != null) return found;
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray())
            {
                var found = FindObject(item, predicate, depth + 1);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static JsonElement? FindArrayByProperty(JsonElement node, string name, int depth = 0)
    {
        if (depth > 14) return null;
        if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in node.EnumerateObject())
            {
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.Array)
                    return property.Value;
                var found = FindArrayByProperty(property.Value, name, depth + 1);
                if (found != null) return found;
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray())
            {
                var found = FindArrayByProperty(item, name, depth + 1);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static string JsonField(string block, params string[] names)
    {
        foreach (string name in names)
        {
            var match = Regex.Match(block,
                @"""" + Regex.Escape(name) + @"""\s*:\s*""(?<value>(?:\\.|[^""\\])*)""",
                RegexOptions.IgnoreCase);
            if (!match.Success) continue;
            try
            {
                string? decoded = JsonSerializer.Deserialize<string>("\"" + match.Groups["value"].Value + "\"");
                if (!string.IsNullOrWhiteSpace(decoded)) return decoded;
            }
            catch
            {
                // 忽略非标准 JSON 片段。
            }
        }
        return "";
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

    private static string CleanBookTitle(string title)
    {
        title = Regex.Replace(title, @"[_|].*$", "").Trim();
        title = Regex.Replace(title, @"(最新章节列表|全文阅读|无弹窗|起点中文网)$", "").Trim();
        return title;
    }

    private static string CleanAuthor(string author)
    {
        author = Clean(author);
        author = Regex.Replace(author, @"^作者\s*[:：]?\s*", "").Trim();
        return author;
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (string value in values)
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        return "";
    }

    private static string Clean(string text)
    {
        string value = ContentParser.RemoveTags(text);
        value = Regex.Replace(value, @"\s+", " ").Trim();
        return value;
    }
}
