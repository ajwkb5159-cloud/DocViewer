using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DocViewer.Core.Online;

/// <summary>
/// 七猫小说。搜索走 api-bc 的签名接口，目录/正文优先走网页 qimaoapi，
/// 失败后回退 api-ks 的签名接口（正文为 AES-CBC 加密）。
/// </summary>
public sealed class QimaoSource : IOnlineSource, IDiscoverSource, ISessionChapterSource
{
    private static readonly TimeSpan LegTimeout = TimeSpan.FromSeconds(20);

    private const string SignKey = "d3dGiJc651gSQ8w1";
    private const string AesKey = "242ccb8230d709e1";
    private const string AppId = "com.kmxs.reader";
    private const string AppVersion = "80400";
    private const string Channel = "qm-guanfang_lf";
    private const string SearchHost = "https://api-bc.wtzw.com";
    private const string ContentHost = "https://api-ks.wtzw.com";
    private const string WebHost = "https://www.qimao.com";

    private const string QmB64 = "+/0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const string QmParamMap = "PXMUlErYWbdJ9saI0oy_HGitgNA8Fk3hfRqC4pmBOuc6Kx5T-2zSZ1VvjQ7DwnLe";

    private readonly SourceDefinition _definition;
    private string _token = "";
    private string? _qmParams;
    private bool _preferApi;

    public QimaoSource(SourceDefinition definition)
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
            return await SearchOnceAsync(keyword.Trim(), page, "", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (NeedsToken(ex))
        {
            string token = await EnsureTokenAsync(ct).ConfigureAwait(false);
            if (token.Length == 0) throw;
            return await SearchOnceAsync(keyword.Trim(), page, token, ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> SearchOnceAsync(string keyword, int page, string token,
        CancellationToken ct)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["extend"] = "",
            ["tab"] = "3",
            ["gender"] = "0",
            ["refresh_state"] = "8",
            ["track_id"] = RandomHex(16) + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["page"] = Math.Max(1, page).ToString(),
            ["book_id"] = "",
            ["book_privacy"] = "1",
            ["wd"] = keyword,
            ["read_preference"] = "4",
            ["is_short_story_user"] = "0"
        };
        parameters["sign"] = SignParams(parameters);

        string url = SearchHost + "/search/v1/words?" + BuildQuery(parameters);
        string text = await HttpSourceClient.GetTextAsync(url, WithHeaders(token),
            "https://www.qimao.com/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);

        using var doc = HttpSourceClient.ParseJson(text);
        ThrowIfError(doc.RootElement);

        var books = JsonPath.Select(doc.RootElement, "data.books");
        if (books.Count == 0)
            throw new InvalidOperationException("七猫搜索没有返回书目：" + Short(text));

        var result = new List<OnlineBookInfo>();
        foreach (var book in books)
        {
            string showType = JsonPath.GetString(book, "show_type");
            if (showType.Length > 0 && showType != "0") continue;

            string id = JsonPath.GetFirstString(book, "id", "book_id");
            string name = JsonPath.GetFirstString(book, "title", "original_title", "book_name");
            if (id.Length == 0 || name.Length == 0) continue;

            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = name,
                Author = JsonPath.GetFirstString(book, "author", "author_name"),
                Intro = JsonPath.GetFirstString(book, "intro", "description"),
                WordCount = ParseInt(JsonPath.GetFirstString(book, "words_num", "word_count", "words")),
                LastChapter = JsonPath.GetFirstString(book, "latest_chapter_title", "last_chapter_title"),
                Category = JsonPath.GetFirstString(book, "category1_name", "category", "ptags")
            });
        }
        return result;
    }

    public async Task<OnlineBookInfo?> GetBookInfoAsync(string bookId, CancellationToken ct)
    {
        // 移动端详情接口通常比网页详情稳定，先走它。
        try
        {
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["id"] = bookId,
                ["imei_ip"] = "2937357107",
                ["teeny_mode"] = "0"
            };
            parameters["sign"] = SignParams(parameters);
            string url = SearchHost + "/api/v4/book/detail?" + BuildQuery(parameters);
            string text = await HttpSourceClient.GetTextAsync(url, WithHeaders(_token),
                "https://www.qimao.com/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
            using var doc = HttpSourceClient.ParseJson(text);
            ThrowIfError(doc.RootElement);
            var book = JsonPath.Select(doc.RootElement, "data.book");
            if (book.Count > 0)
            {
                var info = ParseBookInfo(book[0], bookId);
                if (info.Name.Length > 0) return info;
            }
        }
        catch
        {
            // 继续尝试网页详情
        }

        try
        {
            string url = WebHost + "/qimaoapi/api/book-detail/main-info?book_id=" + HttpSourceClient.UrlEncode(bookId);
            string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(),
                WebHost + "/shuku/" + bookId + "/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
            using var doc = HttpSourceClient.ParseJson(text);
            ThrowIfError(doc.RootElement);
            var book = JsonPath.Select(doc.RootElement, "data.book_detail");
            if (book.Count == 0) book = JsonPath.Select(doc.RootElement, "data.book");
            if (book.Count > 0)
            {
                var info = ParseBookInfo(book[0], bookId);
                if (info.Name.Length > 0) return info;
            }
        }
        catch
        {
            // 详情拿不到就用目录/搜索结果兜底
        }
        return null;
    }

    private OnlineBookInfo ParseBookInfo(JsonElement item, string bookId)
    {
        return new OnlineBookInfo
        {
            SourceId = Id,
            BookId = bookId,
            Name = JsonPath.GetFirstString(item, "title", "book_title", "book_name"),
            Author = JsonPath.GetFirstString(item, "author", "author_name"),
            Intro = JsonPath.GetFirstString(item, "intro", "description"),
            WordCount = ParseInt(JsonPath.GetFirstString(item, "words_num", "word_count", "words")),
            LastChapter = JsonPath.GetFirstString(item, "latest_chapter_title", "last_chapter_title"),
            Category = JsonPath.GetFirstString(item, "category1_name", "category")
        };
    }

    public Task<IReadOnlyList<DiscoverSection>> GetSectionsAsync(CancellationToken ct)
    {
        IReadOnlyList<DiscoverSection> sections = new[]
        {
            new DiscoverSection { Id = "male-hot", Name = "男频 · 大热榜" },
            new DiscoverSection { Id = "male-new", Name = "男频 · 新书榜" },
            new DiscoverSection { Id = "male-end", Name = "男频 · 完结榜" },
            new DiscoverSection { Id = "male-update", Name = "男频 · 更新榜" },
            new DiscoverSection { Id = "female-hot", Name = "女频 · 大热榜" },
            new DiscoverSection { Id = "female-new", Name = "女频 · 新书榜" },
            new DiscoverSection { Id = "female-end", Name = "女频 · 完结榜" },
            new DiscoverSection { Id = "female-update", Name = "女频 · 更新榜" }
        };
        return Task.FromResult(sections);
    }

    public async Task<IReadOnlyList<OnlineBookInfo>> GetSectionBooksAsync(string sectionId, int page,
        CancellationToken ct)
    {
        int isGirl = sectionId.StartsWith("female", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        string kind = sectionId[(sectionId.IndexOf('-') + 1)..];
        int rankType = kind switch
        {
            "new" => 2,
            "end" => 3,
            "update" => 6,
            _ => 1
        };

        try
        {
            return await GetWebRankAsync(isGirl, rankType, page, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string rank = kind switch
            {
                "new" => "new_list",
                "end" => "end_list",
                "update" => "update_list",
                _ => "hot_list"
            };
            return await GetAppRankAsync(isGirl == 1 ? 2 : 1, rank, page, ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> GetWebRankAsync(int isGirl, int rankType, int page,
        CancellationToken ct)
    {
        string date = DateTime.Now.ToString("yyyyMM");
        string url = WebHost + "/api/rank/book-list?is_girl=" + isGirl +
                     "&rank_type=" + rankType +
                     "&date_type=1&date=" + date +
                     "&page=" + Math.Max(1, page);
        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(),
            WebHost + "/paihang/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);

        using var doc = HttpSourceClient.ParseJson(text);
        var list = JsonPath.Select(doc.RootElement, "data.table_data");
        if (list.Count == 0)
            throw new InvalidOperationException("七猫榜单没有返回书目");
        return ParseRankList(list);
    }

    private async Task<IReadOnlyList<OnlineBookInfo>> GetAppRankAsync(int tabType, string rankType, int page,
        CancellationToken ct)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["rank_type"] = rankType,
            ["category_id"] = "0",
            ["category_type"] = "0",
            ["tab_type"] = tabType.ToString(),
            ["imei_ip"] = "2937357107",
            ["book_privacy"] = "1",
            ["read_preference"] = "0",
            ["page_no"] = Math.Max(1, page).ToString()
        };
        parameters["sign"] = SignParams(parameters);

        string url = SearchHost + "/api/v1/leader-board?" + BuildQuery(parameters);
        string text = await HttpSourceClient.GetTextAsync(url, WithHeaders(_token),
            WebHost + "/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);

        using var doc = HttpSourceClient.ParseJson(text);
        ThrowIfError(doc.RootElement);
        var books = JsonPath.Select(doc.RootElement, "data.books");
        if (books.Count == 0) books = JsonPath.Select(doc.RootElement, "data.month_books");
        return ParseRankList(books);
    }

    private IReadOnlyList<OnlineBookInfo> ParseRankList(IReadOnlyList<JsonElement> list)
    {
        var result = new List<OnlineBookInfo>();
        foreach (var item in list)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            string id = JsonPath.GetFirstString(item, "book_id", "bookId", "id");
            string name = ContentParser.RemoveTags(JsonPath.GetFirstString(item, "title", "book_name", "name"));
            if (id.Length == 0 || name.Length == 0) continue;

            string category1 = JsonPath.GetFirstString(item, "category1_name", "category_name");
            string category2 = JsonPath.GetFirstString(item, "category2_name");
            string category = category1.Length == 0
                ? category2
                : category2.Length == 0 ? category1 : category1 + " / " + category2;

            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = name,
                Author = ContentParser.RemoveTags(JsonPath.GetFirstString(item, "author", "author_name")),
                Intro = ContentParser.RemoveTags(JsonPath.GetFirstString(item, "intro", "description")),
                WordCount = ContentParser.ParseWordCount(
                    JsonPath.GetFirstString(item, "words_num", "word_count", "words")),
                LastChapter = ContentParser.RemoveTags(
                    JsonPath.GetFirstString(item, "latest_chapter_title", "last_chapter_title")),
                Category = ContentParser.RemoveTags(category)
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogAsync(string bookId, CancellationToken ct)
    {
        Exception? firstError = null;
        if (_preferApi)
        {
            try
            {
                return await GetCatalogFromApiAsync(bookId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsOtherTransportError(ex))
            {
                firstError = ex;
            }

            try
            {
                var list = await GetCatalogFromWebRequiredAsync(bookId, ct).ConfigureAwait(false);
                _preferApi = false;
                return list;
            }
            catch (Exception webError) when (webError is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    "七猫目录获取失败：" + Short(webError.Message) + " / " + Short(firstError.Message));
            }
        }

        try
        {
            var list = await GetCatalogFromWebRequiredAsync(bookId, ct).ConfigureAwait(false);
            _preferApi = false;
            return list;
        }
        catch (Exception ex) when (IsOtherTransportError(ex))
        {
            firstError = ex;
        }

        try
        {
            var list = await GetCatalogFromApiAsync(bookId, ct).ConfigureAwait(false);
            _preferApi = true;
            return list;
        }
        catch (Exception apiError) when (apiError is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                "七猫目录获取失败：" + Short(apiError.Message) + " / " + Short(firstError?.Message ?? ""));
        }
    }

    private async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogFromWebRequiredAsync(string bookId,
        CancellationToken ct)
    {
        var list = await GetCatalogFromWebAsync(bookId, ct).ConfigureAwait(false);
        if (list.Count == 0) throw new InvalidOperationException("七猫网页目录为空");
        return list;
    }

    private async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogFromWebAsync(string bookId, CancellationToken ct)
    {
        string url = WebHost + "/qimaoapi/api/book/chapter-list?book_id=" + HttpSourceClient.UrlEncode(bookId);
        string text = await HttpSourceClient.GetTextAsync(url, WebDefinition(),
            WebHost + "/shuku/" + bookId + "/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        ThrowIfError(doc.RootElement);
        var chapters = JsonPath.Select(doc.RootElement, "data.chapters");
        if (chapters.Count == 0) chapters = JsonPath.Select(doc.RootElement, "data.chapter_lists");
        return ParseChapters(chapters);
    }

    private async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogFromApiAsync(string bookId, CancellationToken ct)
    {
        string token = await EnsureTokenAsync(ct).ConfigureAwait(false);
        if (token.Length == 0) throw new InvalidOperationException("七猫目录接口缺少 token");
        try
        {
            return await GetCatalogFromApiOnceAsync(bookId, token, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (NeedsToken(ex))
        {
            token = await EnsureTokenAsync(ct, force: true).ConfigureAwait(false);
            if (token.Length == 0) throw;
            return await GetCatalogFromApiOnceAsync(bookId, token, ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogFromApiOnceAsync(string bookId, string token,
        CancellationToken ct)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = bookId };
        parameters["sign"] = SignParams(parameters);
        string url = ContentHost + "/api/v1/chapter/chapter-list?" + BuildQuery(parameters);
        string text = await HttpSourceClient.GetTextAsync(url, WithHeaders(token),
            "https://www.qimao.com/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        ThrowIfError(doc.RootElement);
        var chapters = JsonPath.Select(doc.RootElement, "data.chapter_lists");
        if (chapters.Count == 0) chapters = JsonPath.Select(doc.RootElement, "data.chapters");
        if (chapters.Count == 0) throw new InvalidOperationException("七猫目录为空");
        return ParseChapters(chapters);
    }

    private static bool IsOtherTransportError(Exception ex)
    {
        return ex is not (ChapterAccessException or OperationCanceledException);
    }

    private IReadOnlyList<OnlineChapterInfo> ParseChapters(IReadOnlyList<JsonElement> chapters)
    {
        var list = new List<OnlineChapterInfo>();
        for (int i = 0; i < chapters.Count; i++)
        {
            var item = chapters[i];
            string id = JsonPath.GetFirstString(item, "id", "chapter_id");
            string title = JsonPath.GetFirstString(item, "title", "chapter_title", "name");
            if (id.Length == 0) continue;
            int index = JsonPath.GetInt(item, "index");
            list.Add(new OnlineChapterInfo
            {
                Id = id,
                Title = title.Length > 0 ? title : $"第 {i + 1} 章",
                Index = index > 0 ? index : i + 1,
                WordCount = ParseInt(JsonPath.GetFirstString(item, "words", "word_count", "chapter_word_number")),
                IsVip = JsonPath.GetBool(item, "is_vip") || JsonPath.GetString(item, "is_vip") == "1"
            });
        }
        return list.OrderBy(c => c.Index).ToList();
    }

    public async Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        if (chapter.IsVip) throw new ChapterAccessException(ChapterAccess.PendingIntegration);
        return await GetPublicChapterTextAsync(bookId, chapter, ct).ConfigureAwait(false);
    }

    public async Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, ReaderSession session,
        CancellationToken ct)
    {
        string text = await GetChapterFromWebAsync(bookId, chapter, ct, session).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) throw new ChapterAccessException(ChapterAccess.Trial);
        return text;
    }

    private async Task<string> GetPublicChapterTextAsync(string bookId, OnlineChapterInfo chapter,
        CancellationToken ct)
    {
        Exception? firstError = null;
        if (_preferApi)
        {
            try
            {
                string api = await GetChapterFromApiAsync(bookId, chapter, ct).ConfigureAwait(false);
                _preferApi = true;
                return api;
            }
            catch (Exception ex) when (IsOtherTransportError(ex))
            {
                firstError = ex;
            }

            try
            {
                string web = await GetChapterFromWebRequiredAsync(bookId, chapter, ct).ConfigureAwait(false);
                _preferApi = false;
                return web;
            }
            catch (Exception webError) when (webError is not OperationCanceledException)
            {
                if (webError is ChapterAccessException) throw;
                throw new InvalidOperationException("七猫正文获取失败：" + Short(webError.Message) +
                                                    " / " + Short(firstError!.Message));
            }
        }

        try
        {
            string web = await GetChapterFromWebRequiredAsync(bookId, chapter, ct).ConfigureAwait(false);
            _preferApi = false;
            return web;
        }
        catch (Exception ex) when (IsOtherTransportError(ex))
        {
            firstError = ex;
        }

        try
        {
            string api = await GetChapterFromApiAsync(bookId, chapter, ct).ConfigureAwait(false);
            _preferApi = true;
            return api;
        }
        catch (Exception apiError) when (apiError is not OperationCanceledException)
        {
            if (apiError is ChapterAccessException) throw;
            throw new InvalidOperationException("七猫正文获取失败：" + Short(apiError.Message) +
                                                (firstError != null ? " / " + Short(firstError.Message) : ""));
        }
    }

    private async Task<string> GetChapterFromWebRequiredAsync(string bookId, OnlineChapterInfo chapter,
        CancellationToken ct)
    {
        string text = await GetChapterFromWebAsync(bookId, chapter, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("七猫网页正文为空");
        return text;
    }

    private async Task<string> GetChapterFromWebAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct,
        ReaderSession? session = null)
    {
        string url = WebHost + "/qimaoapi/api/book/chapter";
        string form = "book_id=" + HttpSourceClient.UrlEncode(bookId) +
                      "&chapter_id=" + HttpSourceClient.UrlEncode(chapter.Id);
        string referer = $"{WebHost}/shuku/{bookId}-{chapter.Id}/";
        string text = await HttpSourceClient.PostFormAsync(url, form, WebDefinition(), referer, ct,
            deadline: LegTimeout, maxAttempts: 2, session: session).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        ThrowIfError(doc.RootElement);
        if (session == null &&
            (JsonPath.GetBool(doc.RootElement, "data.is_vip") || JsonPath.GetBool(doc.RootElement, "data.is_lock")))
            throw new ChapterAccessException(ChapterAccess.PendingIntegration);
        if (JsonPath.GetBool(doc.RootElement, "data.is_preview") || JsonPath.GetBool(doc.RootElement, "data.is_trial"))
            throw new ChapterAccessException(ChapterAccess.Trial);
        string content = JsonPath.GetString(doc.RootElement, "data.content");
        if (string.IsNullOrWhiteSpace(content)) return "";
        return DecodeContent(content);
    }

    private async Task<string> GetChapterFromApiAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        string token = await EnsureTokenAsync(ct).ConfigureAwait(false);
        if (token.Length == 0) throw new InvalidOperationException("七猫正文接口缺少 token");
        try
        {
            return await GetChapterFromApiOnceAsync(bookId, chapter, token, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (NeedsToken(ex))
        {
            token = await EnsureTokenAsync(ct, force: true).ConfigureAwait(false);
            if (token.Length == 0) throw;
            return await GetChapterFromApiOnceAsync(bookId, chapter, token, ct).ConfigureAwait(false);
        }
    }

    private async Task<string> GetChapterFromApiOnceAsync(string bookId, OnlineChapterInfo chapter, string token,
        CancellationToken ct)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = bookId,
            ["chapterId"] = chapter.Id
        };
        parameters["sign"] = SignParams(parameters);
        string url = ContentHost + "/api/v1/chapter/content?" + BuildQuery(parameters);
        string text = await HttpSourceClient.GetTextAsync(url, WithHeaders(token),
            "https://www.qimao.com/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
        using var doc = HttpSourceClient.ParseJson(text);
        ThrowIfError(doc.RootElement);
        if (JsonPath.GetBool(doc.RootElement, "data.is_vip") || JsonPath.GetBool(doc.RootElement, "data.is_lock"))
            throw new ChapterAccessException(ChapterAccess.PendingIntegration);
        if (JsonPath.GetBool(doc.RootElement, "data.is_preview") || JsonPath.GetBool(doc.RootElement, "data.is_trial"))
            throw new ChapterAccessException(ChapterAccess.Trial);
        string content = JsonPath.GetString(doc.RootElement, "data.content");
        if (string.IsNullOrWhiteSpace(content)) throw new InvalidOperationException("正文为空");
        return DecodeContent(content);
    }

    private static string DecodeContent(string content)
    {
        // qimao.com 的免费章节直接给 HTML；api-ks 给 Base64(AES-CBC)。
        if (content.TrimStart().StartsWith("<", StringComparison.Ordinal))
            return ContentParser.HtmlToText(content);

        if (content.Length > 32 && !content.Contains('<') && !content.Contains('\n'))
        {
            try
            {
                byte[] raw = HttpSourceClient.AesCbcDecryptBytes(content, AesKey);
                if (raw.Length > 4 && raw[0] == 0x50 && raw[1] == 0x4B)
                    return ExtractEpubText(raw);

                string plain = Encoding.UTF8.GetString(raw);
                return plain.TrimStart().StartsWith("<", StringComparison.Ordinal)
                    ? ContentParser.HtmlToText(plain)
                    : plain;
            }
            catch
            {
                // 不是加密内容就按普通文本处理
            }
        }

        return content;
    }

    private static string ExtractEpubText(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var builder = new StringBuilder();
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) &&
                    !entry.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) &&
                    !entry.FullName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                    continue;

                using var reader = new StreamReader(entry.Open(), Encoding.UTF8, true);
                string html = reader.ReadToEnd();
                builder.AppendLine(ContentParser.HtmlToText(html));
            }
            return builder.ToString();
        }
        catch
        {
            return "";
        }
    }

    private async Task<string> EnsureTokenAsync(CancellationToken ct, bool force = false)
    {
        if (!force && _token.Length > 0) return _token;
        _token = "";
        try
        {
            string form = "cancell_check=1&gender=0&sign=" +
                          HttpSourceClient.Md5Hex("cancell_check=1gender=0" + SignKey);
            string text = await HttpSourceClient.PostFormAsync(
                "https://xiaoshuo.wtzw.com/api/v1/login/tourist", form, WithHeaders(""),
                "https://www.qimao.com/", ct, deadline: LegTimeout, maxAttempts: 2).ConfigureAwait(false);
            using var doc = HttpSourceClient.ParseJson(text);
            ThrowIfError(doc.RootElement);
            _token = JsonPath.GetString(doc.RootElement, "data.token");
        }
        catch
        {
            _token = "";
        }
        return _token;
    }

    private SourceDefinition WithHeaders(string token)
    {
        var clone = _definition.Clone();
        foreach (var pair in BuildHeaders(token))
            clone.Headers[pair.Key] = pair.Value;
        return clone;
    }

    private SourceDefinition WebDefinition()
    {
        var clone = _definition.Clone();
        clone.Headers["Referer"] = WebHost + "/";
        clone.Headers["User-Agent"] = HttpSourceClient.BrowserUserAgent;
        return clone;
    }

    private Dictionary<string, string> BuildHeaders(string token)
    {
        string qmParams = QmParams();
        string signInput = "AUTHORIZATION=" + token +
                           "app-version=" + AppVersion +
                           "application-id=" + AppId +
                           "channel=" + Channel +
                           "is-white=0" +
                           "net-env=1" +
                           "platform=android" +
                           "qm-params=" + qmParams +
                           "reg=";
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string date = DateTime.Now.ToString("yyyyMMdd");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["authorization"] = token,
            ["app-version"] = AppVersion,
            ["application-id"] = AppId,
            ["channel"] = Channel,
            ["is-white"] = "0",
            ["net-env"] = "1",
            ["platform"] = "android",
            ["qm-params"] = qmParams,
            ["reg"] = "",
            ["sign"] = HttpSourceClient.Md5Hex(signInput + SignKey),
            ["qm-uaf"] = date + "-",
            ["qm-it"] = now.ToString(),
            ["qm-ii"] = (now % 10000000000).ToString(),
            ["no-permiss"] = "3",
            ["user-agent"] = "webviewversion/0",
            ["qm-request-id"] = HttpSourceClient.Md5Hex(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + RandomHex(8))
        };
        return headers;
    }

    private string QmParams()
    {
        if (_qmParams != null) return _qmParams;

        string sourceUid = RandomHex(16);
        string uuid = RandomHex(32);
        string deviceId = RandomHex(16);
        string json = "{" +
                      "\"gender\":\"0\"," +
                      "\"static_score\":\"0\"," +
                      "\"uuid\":\"" + uuid + "\"," +
                      "\"device-id\":\"" + deviceId + "\"," +
                      "\"mac\":\"02:00:00:00:00:00\"," +
                      "\"sourceuid\":\"" + sourceUid + "\"," +
                      "\"sys-ver\":\"13\"," +
                      "\"phone-level\":\"1\"," +
                      "\"app_ver\":\"" + AppVersion + "\"," +
                      "\"imei\":\"\"," +
                      "\"model\":\"Pixel 6\"," +
                      "\"wlb-imei\":\"\"," +
                      "\"wlb-uid\":\"" + sourceUid + "\"," +
                      "\"client-id\":\"" + sourceUid + "\"," +
                      "\"brand\":\"google\"," +
                      "\"make\":\"Google\"," +
                      "\"net_env\":\"1\"}";
        _qmParams = QmParamEncode(json);
        return _qmParams;
    }

    private static string QmParamEncode(string value)
    {
        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=');
        var builder = new StringBuilder(b64.Length);
        foreach (char c in b64)
        {
            int index = QmB64.IndexOf(c);
            builder.Append(index >= 0 && index < QmParamMap.Length ? QmParamMap[index] : c);
        }
        return builder.ToString();
    }

    private static string SignParams(Dictionary<string, string> parameters)
    {
        var builder = new StringBuilder();
        foreach (string key in parameters.Keys.OrderBy(k => k, StringComparer.Ordinal))
            builder.Append(key).Append('=').Append(parameters[key]);
        builder.Append(SignKey);
        return HttpSourceClient.Md5Hex(builder.ToString());
    }

    private static string BuildQuery(Dictionary<string, string> parameters)
    {
        return string.Join("&", parameters.Select(p =>
            HttpSourceClient.UrlEncode(p.Key) + "=" + HttpSourceClient.UrlEncode(p.Value)));
    }

    private static void ThrowIfError(JsonElement root)
    {
        if (root.TryGetProperty("errors", out var errors))
        {
            string message = JsonPath.GetFirstString(errors, "details", "message", "title");
            if (message.Length == 0) message = errors.ToString();
            throw new InvalidOperationException(message);
        }

        if (root.TryGetProperty("code", out var code))
        {
            string codeText = code.ToString();
            if (codeText is not ("0" or "200"))
            {
                string message = JsonPath.GetFirstString(root, "message", "msg", "errMsg");
                throw new InvalidOperationException(message.Length > 0 ? message : "code " + codeText);
            }
        }
    }

    private static bool NeedsToken(Exception ex)
    {
        string message = ex.Message;
        return message.Contains("验签") || message.Contains("授权") || message.Contains("token",
                   StringComparison.OrdinalIgnoreCase) ||
               message.Contains("参数错误") || message.Contains("HTTP 401") || message.Contains("HTTP 403");
    }

    private static string RandomHex(int length)
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(length / 2 + 1))
            .ToLowerInvariant()[..length];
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
