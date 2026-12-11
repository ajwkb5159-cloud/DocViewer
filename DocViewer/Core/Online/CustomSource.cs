using System.Text.Json;
using System.Text.RegularExpressions;

namespace DocViewer.Core.Online;

/// <summary>
/// 用户自定义书源：只做 HTTP 请求 + JSON 路径/正则解析，不执行任何脚本。
/// URL 支持 {keyword} {page} {bookId} {chapterId} 占位符。
/// </summary>
public sealed class CustomSource : IOnlineSource
{
    private static readonly RegexOptions RegexOptionsFlags =
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private readonly SourceDefinition _definition;

    public CustomSource(SourceDefinition definition)
    {
        _definition = definition;
    }

    public SourceDefinition Definition => _definition;
    public string Id => _definition.Id;
    public string Name => _definition.Name;

    public async Task<IReadOnlyList<OnlineBookInfo>> SearchAsync(string keyword, int page, CancellationToken ct)
    {
        var spec = _definition.Search;
        if (string.IsNullOrWhiteSpace(spec.Url))
            throw new InvalidOperationException("书源没有配置搜索接口");

        string text = await RequestAsync(spec, keyword, page, "", "", ct).ConfigureAwait(false);
        var result = new List<OnlineBookInfo>();

        if (spec.Format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = HttpSourceClient.ParseJson(text);
            var items = JsonPath.Select(doc.RootElement,
                string.IsNullOrWhiteSpace(spec.ListPath) ? "" : spec.ListPath);
            foreach (var item in items)
            {
                string id = JsonPath.GetFirstString(item, spec.IdField, "id", "book_id", "bookId");
                string name = JsonPath.GetFirstString(item, spec.TitleField, "title", "book_name", "name");
                if (id.Length == 0 || name.Length == 0) continue;

                result.Add(new OnlineBookInfo
                {
                    SourceId = Id,
                    BookId = id,
                    Name = name,
                    Author = JsonPath.GetFirstString(item, spec.AuthorField, "author", "author_name"),
                    Intro = JsonPath.GetFirstString(item, spec.IntroField, "intro", "description", "book_abstract"),
                    WordCount = ParseInt(JsonPath.GetFirstString(item, spec.WordsField,
                        "words", "word_count", "words_num")),
                    LastChapter = JsonPath.GetFirstString(item, "last_chapter_title", "latest_chapter_title"),
                    Category = JsonPath.GetFirstString(item, "category", "category_name")
                });
            }
            return result;
        }

        if (!TryRegex(spec.Regex, text, out var matches))
            throw new InvalidOperationException("书源搜索正则无效或为空");

        foreach (Match match in matches)
        {
            string id = Group(match, "id");
            if (id.Length == 0) continue;
            result.Add(new OnlineBookInfo
            {
                SourceId = Id,
                BookId = id,
                Name = Fallback(Group(match, "title"), id),
                Author = Group(match, "author"),
                Intro = Group(match, "intro"),
                WordCount = ParseInt(Group(match, "words"))
            });
        }
        return result;
    }

    public Task<OnlineBookInfo?> GetBookInfoAsync(string bookId, CancellationToken ct)
    {
        return Task.FromResult<OnlineBookInfo?>(new OnlineBookInfo
        {
            SourceId = Id,
            BookId = bookId,
            Name = bookId
        });
    }

    public async Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogAsync(string bookId, CancellationToken ct)
    {
        var spec = _definition.Catalog;
        if (string.IsNullOrWhiteSpace(spec.Url))
            throw new InvalidOperationException("书源没有配置目录接口");

        string text = await RequestAsync(spec, "", 1, bookId, "", ct).ConfigureAwait(false);
        var result = new List<OnlineChapterInfo>();

        if (spec.Format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = HttpSourceClient.ParseJson(text);
            var items = JsonPath.Select(doc.RootElement,
                string.IsNullOrWhiteSpace(spec.ListPath) ? "" : spec.ListPath);
            int index = 0;
            foreach (var item in items)
            {
                string id = JsonPath.GetFirstString(item, spec.IdField, "id", "chapter_id");
                if (id.Length == 0) continue;
                index++;
                int given = JsonPath.GetInt(item, "index");
                result.Add(new OnlineChapterInfo
                {
                    Id = id,
                    Title = Fallback(JsonPath.GetFirstString(item, spec.TitleField, "title", "name"),
                        $"第 {index} 章"),
                    Index = given > 0 ? given : index,
                    WordCount = ParseInt(JsonPath.GetFirstString(item, spec.WordsField,
                        "words", "word_count", "words_num")),
                    IsVip = JsonPath.GetBool(item, "is_vip") || JsonPath.GetBool(item, "vip")
                });
            }
            return result.OrderBy(c => c.Index).ToList();
        }

        if (!TryRegex(spec.Regex, text, out var matches))
            throw new InvalidOperationException("书源目录正则无效或为空");

        int order = 0;
        foreach (Match match in matches)
        {
            string id = Group(match, "id");
            if (id.Length == 0) continue;
            order++;
            result.Add(new OnlineChapterInfo
            {
                Id = id,
                Title = Fallback(Group(match, "title"), $"第 {order} 章"),
                Index = order,
                WordCount = ParseInt(Group(match, "words"))
            });
        }
        return result;
    }

    public async Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct)
    {
        var spec = _definition.Content;
        if (string.IsNullOrWhiteSpace(spec.Url))
            throw new InvalidOperationException("书源没有配置正文接口");

        string text = await RequestAsync(spec, "", 1, bookId, chapter.Id, ct).ConfigureAwait(false);
        string content = text;

        if (spec.Format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = HttpSourceClient.ParseJson(text);
            content = FirstNonEmpty(
                JsonPath.GetString(doc.RootElement, spec.ContentPath),
                JsonPath.GetString(doc.RootElement, "data.content"),
                JsonPath.GetString(doc.RootElement, "content"),
                JsonPath.GetString(doc.RootElement, "chapter.content"),
                JsonPath.GetString(doc.RootElement, "data.chapter.content"));
        }
        else if (!string.IsNullOrWhiteSpace(spec.Regex) && TryRegex(spec.Regex, text, out var matches))
        {
            var match = matches.FirstOrDefault();
            if (match != null)
                content = FirstNonEmpty(Group(match, "content"), text);
        }

        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("书源正文解析为空");

        content = content.Trim();
        bool looksHtml = content.Contains("<p", StringComparison.OrdinalIgnoreCase) ||
                         content.Contains("<br", StringComparison.OrdinalIgnoreCase) ||
                         content.Contains("<div", StringComparison.OrdinalIgnoreCase);
        return looksHtml ? ContentParser.HtmlToText(content) : content;
    }

    private async Task<string> RequestAsync(EndpointSpec spec, string keyword, int page, string bookId,
        string chapterId, CancellationToken ct)
    {
        string url = Expand(spec.Url, keyword, page, bookId, chapterId);
        string referer = _definition.Headers.TryGetValue("Referer", out string? value) ? value : "";
        string body = Expand(spec.Body, keyword, page, bookId, chapterId);
        bool post = spec.Method.Equals("POST", StringComparison.OrdinalIgnoreCase);
        string encoding = string.IsNullOrWhiteSpace(spec.Encoding) ? _definition.Encoding : spec.Encoding;

        if (!post)
            return await HttpSourceClient.GetTextAsync(url, _definition, referer, ct, encoding)
                .ConfigureAwait(false);

        if (body.TrimStart().StartsWith("{", StringComparison.Ordinal))
            return await HttpSourceClient.PostJsonAsync(url, body, _definition, referer, ct, encoding)
                .ConfigureAwait(false);

        return await HttpSourceClient.PostFormAsync(url, body, _definition, referer, ct, encoding)
            .ConfigureAwait(false);
    }

    private static string Expand(string template, string keyword, int page, string bookId, string chapterId)
    {
        if (string.IsNullOrEmpty(template)) return "";
        return template
            .Replace("{keyword}", HttpSourceClient.UrlEncode(keyword))
            .Replace("{page}", Math.Max(1, page).ToString())
            .Replace("{bookId}", HttpSourceClient.UrlEncode(bookId))
            .Replace("{chapterId}", HttpSourceClient.UrlEncode(chapterId));
    }

    private static bool TryRegex(string pattern, string text, out MatchCollection matches)
    {
        matches = null!;
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        try
        {
            matches = Regex.Matches(text, pattern, RegexOptionsFlags, TimeSpan.FromSeconds(2));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string Group(Match match, string name)
    {
        var group = match.Groups[name];
        return group.Success ? ContentParser.CleanLine(group.Value) : "";
    }

    private static string Fallback(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static int ParseInt(string text) => int.TryParse(text, out int value) ? value : 0;
}
