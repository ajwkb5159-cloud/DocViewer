using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DocViewer.Core;

public static class BookLoader
{
    public static Book Load(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        Book book = ext == ".epub" ? EpubBookLoader.Load(path) : LoadText(path);
        book.Path = path;
        if (string.IsNullOrWhiteSpace(book.Name))
            book.Name = Path.GetFileNameWithoutExtension(path);
        book.Recount();
        return book;
    }

    public static Book LoadText(string path)
    {
        string text = TextDecoder.ReadAllText(path);
        string name = Path.GetFileNameWithoutExtension(path);
        return FromText(name, text);
    }

    private static readonly Regex ChapterRx = new(
        @"^(?:(?:第\s*[0-9０-９零〇一二三四五六七八九十百千万两]+\s*[章节回卷篇集部话幕])|(?:序章|楔子|引子|尾声|后记|终章|番外)|(?:Chapter\s+\d+)|(?:\d{1,3}[、.．]\s*\S))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static bool IsChapterLine(string line)
    {
        if (line.Length > 48) return false;
        if (line.EndsWith("。") || line.EndsWith("，") || line.EndsWith("；")) return false;
        return ChapterRx.IsMatch(line);
    }

    public static Book FromText(string name, string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var chapters = new List<Chapter>();
        string? title = null;
        var buffer = new List<string>();

        void Commit()
        {
            if (buffer.Count == 0 && title == null) return;
            var paras = new List<Paragraph>();
            if (!string.IsNullOrWhiteSpace(title))
                paras.Add(new Paragraph { Text = title, IsHeading = true });
            foreach (var line in buffer)
                paras.Add(new Paragraph { Text = line });
            if (paras.Count > 0)
            {
                chapters.Add(new Chapter
                {
                    Title = string.IsNullOrWhiteSpace(title) ? name : title!,
                    Paragraphs = paras
                });
            }
            buffer.Clear();
            title = null;
        }

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim().Trim('\u3000', '\uFEFF').Trim();
            if (line.Length == 0) continue;
            if (line.Length <= 80 && IsChapterLine(line))
            {
                Commit();
                title = line;
            }
            else
            {
                buffer.Add(line);
            }
        }
        Commit();

        if (chapters.Count == 0)
            chapters.Add(new Chapter { Title = name, Paragraphs = new List<Paragraph>() });

        var book = new Book { Name = name, Chapters = SplitLarge(chapters, 12000) };
        book.Recount();
        return book;
    }

    private static List<Chapter> SplitLarge(List<Chapter> source, int maxChars)
    {
        var result = new List<Chapter>();
        foreach (var chapter in source)
        {
            int total = chapter.Paragraphs.Sum(p => p.Text.Length);
            if (total <= maxChars)
            {
                result.Add(chapter);
                continue;
            }

            var parts = new List<List<Paragraph>>();
            var current = new List<Paragraph>();
            int size = 0;
            foreach (var p in chapter.Paragraphs)
            {
                if (size > 0 && size + p.Text.Length > maxChars)
                {
                    parts.Add(current);
                    current = new List<Paragraph>();
                    size = 0;
                }
                current.Add(p);
                size += p.Text.Length;
            }
            if (current.Count > 0) parts.Add(current);

            for (int i = 0; i < parts.Count; i++)
            {
                result.Add(new Chapter
                {
                    Title = i == 0 ? chapter.Title : $"{chapter.Title}（{i + 1}）",
                    Paragraphs = parts[i]
                });
            }
        }
        return result;
    }
}

/// <summary>文本编码识别：BOM → UTF-8 → GB18030。</summary>
public static class TextDecoder
{
    public static string ReadAllText(string path)
    {
        return Decode(File.ReadAllBytes(path));
    }

    /// <summary>自动识别编码解码；在线书源也复用这套逻辑。</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return "";

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        if (LooksLikeUtf16Le(bytes))
            return Encoding.Unicode.GetString(bytes);

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 不是合法 UTF-8，按中文常见编码处理
        }

        return DecodeCodePage(bytes, 54936)   // GB18030
               ?? DecodeCodePage(bytes, 936)   // GBK
               ?? Encoding.Latin1.GetString(bytes);
    }

    /// <summary>按指定编码解码；encoding 为空或 auto 时自动识别。</summary>
    public static string Decode(byte[] bytes, string? encoding)
    {
        if (string.IsNullOrWhiteSpace(encoding) || encoding.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return Decode(bytes);

        try
        {
            return encoding.ToLowerInvariant() switch
            {
                "utf-8" or "utf8" => new UTF8Encoding(false, true).GetString(bytes),
                "gbk" or "gb2312" => DecodeCodePage(bytes, 936) ?? Decode(bytes),
                "gb18030" => DecodeCodePage(bytes, 54936) ?? Decode(bytes),
                "utf-16" or "utf16" or "unicode" => Encoding.Unicode.GetString(bytes),
                _ => Encoding.GetEncoding(encoding).GetString(bytes)
            };
        }
        catch
        {
            return Decode(bytes);
        }
    }

    private static bool LooksLikeUtf16Le(byte[] bytes)
    {
        if (bytes.Length < 16) return false;
        int zeros = 0;
        int limit = Math.Min(bytes.Length, 400);
        for (int i = 1; i < limit; i += 2)
            if (bytes[i] == 0) zeros++;
        return zeros > (limit / 2) * 0.6;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] multiByteStr,
        int cbMultiByte, [Out] char[]? wideCharStr, int cchWideChar);

    private static string? DecodeCodePage(byte[] bytes, uint codePage)
    {
        try
        {
            int length = MultiByteToWideChar(codePage, 0, bytes, bytes.Length, null, 0);
            if (length <= 0) return null;
            var chars = new char[length];
            int written = MultiByteToWideChar(codePage, 0, bytes, bytes.Length, chars, length);
            if (written <= 0) return null;
            return new string(chars, 0, written);
        }
        catch
        {
            return null;
        }
    }
}

public static class EpubBookLoader
{
    public static Book Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        string opfPath = FindOpfPath(zip);
        var opfEntry = zip.GetEntry(opfPath) ?? throw new InvalidDataException("无法解析 EPUB 结构");
        XDocument opf;
        using (var stream = opfEntry.Open())
            opf = XDocument.Load(stream);

        var manifest = new Dictionary<string, string>();
        foreach (var item in opf.Descendants().Where(e => e.Name.LocalName == "item"))
        {
            string? id = item.Attribute("id")?.Value;
            string? href = item.Attribute("href")?.Value;
            string type = item.Attribute("media-type")?.Value ?? "";
            if (id == null || href == null) continue;
            if (type.Contains("html") || href.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
                || href.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || href.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                manifest[id] = href;
        }

        string baseDir = opfPath.Contains('/') ? opfPath[..(opfPath.LastIndexOf('/') + 1)] : "";
        var chapters = new List<Chapter>();
        int index = 0;

        foreach (var itemref in opf.Descendants().Where(e => e.Name.LocalName == "itemref"))
        {
            string? idref = itemref.Attribute("idref")?.Value;
            if (idref == null || !manifest.TryGetValue(idref, out string? href)) continue;
            string entryPath = Normalize(baseDir + Uri.UnescapeDataString(href));
            var entry = zip.GetEntry(entryPath);
            if (entry == null) continue;

            string html;
            using (var stream = entry.Open())
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                html = reader.ReadToEnd();

            var (title, paragraphs) = ParseHtml(html);
            if (paragraphs.Count == 0) continue;

            index++;
            string chapterTitle = string.IsNullOrWhiteSpace(title) ? $"第 {index} 节" : title!.Trim();
            var list = new List<Paragraph> { new() { Text = chapterTitle, IsHeading = true } };
            list.AddRange(paragraphs);
            chapters.Add(new Chapter { Title = chapterTitle, Paragraphs = list });
        }

        string name = Path.GetFileNameWithoutExtension(path);
        if (chapters.Count == 0)
            chapters.Add(new Chapter { Title = name, Paragraphs = new List<Paragraph>() });

        var book = new Book { Name = name, Chapters = chapters };
        book.Recount();
        return book;
    }

    private static string FindOpfPath(ZipArchive zip)
    {
        var container = zip.GetEntry("META-INF/container.xml");
        if (container != null)
        {
            try
            {
                using var stream = container.Open();
                var doc = XDocument.Load(stream);
                string? full = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
                if (!string.IsNullOrWhiteSpace(full)) return full!;
            }
            catch
            {
                // 结构损坏时退回猜测路径
            }
        }
        var opf = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
        return opf?.FullName ?? "OEBPS/content.opf";
    }

    private static string Normalize(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        var stack = new List<string>();
        foreach (var part in parts)
        {
            if (part == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
            }
            else if (part != "." && part.Length > 0)
            {
                stack.Add(part);
            }
        }
        return string.Join("/", stack);
    }

    private static (string? title, List<Paragraph> paragraphs) ParseHtml(string html)
    {
        var paragraphs = new List<Paragraph>();

        string? title = null;
        var titleMatch = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (titleMatch.Success) title = Strip(titleMatch.Groups[1].Value);

        var headMatch = Regex.Match(html, @"<h[12][^>]*>(.*?)</h[12]>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (headMatch.Success)
        {
            string heading = Strip(headMatch.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(heading)) title = heading;
        }

        string body = Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", " ",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"</(p|div|h[1-6]|li|tr|blockquote)>", "\n", RegexOptions.IgnoreCase);
        body = Regex.Replace(body, @"<[^>]+>", "");
        body = WebUtility.HtmlDecode(body);

        foreach (var raw in body.Split('\n'))
        {
            string line = raw.Trim().Trim('\u3000').Trim();
            if (line.Length == 0) continue;
            if (!string.IsNullOrWhiteSpace(title) && line == title) continue;
            paragraphs.Add(new Paragraph { Text = line });
        }

        return (title, paragraphs);
    }

    private static string Strip(string html)
    {
        string text = Regex.Replace(html, @"<[^>]+>", " ");
        return WebUtility.HtmlDecode(text).Trim();
    }
}
