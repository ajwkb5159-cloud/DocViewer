using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DocViewer.Core.Online;

/// <summary>把接口返回的 HTML / 纯文本整理成适合排版的段落。</summary>
public static class ContentParser
{
    private static readonly Regex ScriptStyle = new(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex BrTag = new(@"<br\s*/?>", RegexOptions.IgnoreCase);
    private static readonly Regex BlockEnd = new(@"</(p|div|h[1-6]|li|tr|blockquote|section|article)>", RegexOptions.IgnoreCase);
    private static readonly Regex AnyTag = new(@"<[^>]+>");
    private static readonly Regex AdLine = new(
        @"^(本章未完|请点击下一页|请记住本站|求收藏|求推荐|求月票|加入书签|上一章|下一章|目录|www\.|https?://|手机用户请|最新网址|本站域名|笔趣阁)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<string> ToParagraphs(string text, bool isHtml)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        string body = isHtml ? HtmlToText(text) : text.Replace("\r\n", "\n").Replace('\r', '\n');
        var result = new List<string>();
        foreach (string raw in body.Split('\n'))
        {
            string line = CleanLine(raw);
            if (line.Length == 0) continue;
            if (AdLine.IsMatch(line)) continue;
            result.Add(line);
        }
        return result;
    }

    public static string HtmlToText(string html)
    {
        string body = ScriptStyle.Replace(html, " ");
        body = BrTag.Replace(body, "\n");
        body = BlockEnd.Replace(body, "\n");
        body = AnyTag.Replace(body, "");
        body = WebUtility.HtmlDecode(body);
        return body.Replace("\u00a0", " ");
    }

    public static string StripHtml(string html)
    {
        string text = AnyTag.Replace(html, " ");
        return WebUtility.HtmlDecode(text).Trim();
    }

    /// <summary>去掉标签但不补空格，适合书名/章节名这类中文短文本。</summary>
    public static string RemoveTags(string html)
    {
        string text = AnyTag.Replace(html, "");
        return WebUtility.HtmlDecode(text).Trim();
    }

    /// <summary>解析「948.34万字」「1.2亿字」「1234」这类字数文本。</summary>
    public static int ParseWordCount(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        text = text.Trim().Replace(",", "").Replace("，", "");

        if (text.EndsWith("亿字", StringComparison.Ordinal))
            return ToCount(text[..^2], 100_000_000);
        if (text.EndsWith("万字", StringComparison.Ordinal))
            return ToCount(text[..^2], 10_000);
        if (text.EndsWith("字", StringComparison.Ordinal))
            text = text[..^1];
        if (text.EndsWith("亿", StringComparison.Ordinal))
            return ToCount(text[..^1], 100_000_000);
        if (text.EndsWith("万", StringComparison.Ordinal))
            return ToCount(text[..^1], 10_000);

        return int.TryParse(text, out int value) ? value : 0;
    }

    private static int ToCount(string number, int unit)
    {
        if (!double.TryParse(number, out double value)) return 0;
        double result = value * unit;
        return result > int.MaxValue ? int.MaxValue : (int)result;
    }

    public static string CleanLine(string line)
    {
        return line.Trim().Trim('\u3000', '\uFEFF', '\u00a0').Trim();
    }

    public static string NormalizePlain(string text, bool isHtml)
    {
        var paragraphs = ToParagraphs(text, isHtml);
        return string.Join("\n", paragraphs);
    }

    /// <summary>从任意 JSON 文本里截取一个对象的原文，容忍字符串中的花括号。</summary>
    public static string? ExtractJsonObject(string text, string marker)
    {
        int start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        int brace = text.IndexOf('{', start);
        if (brace < 0) return null;

        bool inString = false;
        bool escaped = false;
        int depth = 0;
        for (int i = brace; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return text.Substring(brace, i - brace + 1);
            }
        }
        return null;
    }

    public static bool ContainsPrivateUse(string text)
    {
        foreach (char c in text)
            if (c >= '\uE000' && c <= '\uF8FF') return true;
        return false;
    }
}
