namespace DocViewer.Core;

public sealed class Paragraph
{
    public string Text { get; set; } = "";
    public bool IsHeading { get; set; }
}

public sealed class Chapter
{
    public string Title { get; set; } = "";
    public List<Paragraph> Paragraphs { get; set; } = new();

    /// <summary>在线书源的章节 id；本地书为空。</summary>
    public string RemoteId { get; set; } = "";

    /// <summary>在线目录给出的字数，未加载时用于统计。</summary>
    public int WordCount { get; set; }

    /// <summary>本地章节默认已加载；在线章节按需下载后置为 true。</summary>
    public bool IsLoaded { get; set; } = true;

    /// <summary>章节被站点锁定/付费且当前无权限。</summary>
    public bool IsUnavailable { get; set; }

    /// <summary>目录标记的会员/锁定章节。</summary>
    public bool IsVip { get; set; }

    public int CountCharacters() => IsLoaded
        ? Paragraphs.Where(p => !p.IsHeading).Sum(p => p.Text.Length)
        : Math.Max(0, WordCount);

    public string LoadError { get; set; } = "";
}

public sealed class Book
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public List<Chapter> Chapters { get; set; } = new();
    public int CharCount { get; set; }

    /// <summary>在线书源 id；本地书为空。</summary>
    public string SourceId { get; set; } = "";
    public string RemoteId { get; set; } = "";
    public string Author { get; set; } = "";
    public string Intro { get; set; } = "";

    /// <summary>从缓存打开时建议的起始位置。</summary>
    public int StartChapter { get; set; }
    public int StartPage { get; set; }

    public bool IsOnline => !string.IsNullOrEmpty(SourceId);

    public void Recount()
    {
        CharCount = Chapters.Sum(c => c.CountCharacters());
    }
}

/// <summary>排版后的一行（Word / PDF 用）或表格里的一行（Excel 用）。</summary>
public sealed class PageLine
{
    public string Text { get; set; } = "";
    public bool IsHeading { get; set; }
    public string FontFamily { get; set; } = "宋体";
    public double FontSize { get; set; } = 16;
    public double LineHeight { get; set; } = 27;
    public bool Bold { get; set; }
    public double MarginTop { get; set; }
    public string Color { get; set; } = "#262626";

    /// <summary>Excel 行模式下的实测行高；其他外壳忽略。</summary>
    public double RowHeight { get; set; }
}

public sealed class PageStatus
{
    public const string LoadingDots = "......";

    public int Page { get; set; } = 1;
    public int Total { get; set; } = 1;
    public int Words { get; set; }
    public double Zoom { get; set; } = 1;
    public string Chapter { get; set; } = "";

    /// <summary>当前页之前累计的 Excel 数据行数，用于连续行号。</summary>
    public int FirstRow { get; set; }

    /// <summary>章节正在加载/加载失败时显示提示页。</summary>
    public bool IsLoading { get; set; }
    public bool IsError { get; set; }
    public string LoadingText { get; set; } = "";
}

public sealed class PaginateConfig
{
    public double Width { get; set; } = 554;
    public double Height { get; set; } = 933;
    public string BodyFamily { get; set; } = "宋体";
    public double BodySize { get; set; } = 16;
    public double BodyLine { get; set; } = 27;
    public string HeadFamily { get; set; } = "微软雅黑";
    public double HeadSize { get; set; } = 21;
    public double HeadLine { get; set; } = 30;
    public double HeadSpaceBefore { get; set; } = 14;
    public double HeadSpaceAfter { get; set; } = 6;
    public bool RowsMode { get; set; }
    public int RowsPerPage { get; set; } = 16;

    /// <summary>Excel 行模式的行高测量函数（文本、是否标题）；未设置时用固定行高。</summary>
    public Func<string, bool, double>? MeasureRow { get; set; }
}

public enum SkinKind
{
    Word,
    Excel,
    Pdf
}
