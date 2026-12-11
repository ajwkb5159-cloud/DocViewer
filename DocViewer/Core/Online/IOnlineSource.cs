namespace DocViewer.Core.Online;

public sealed class OnlineBookInfo
{
    public string SourceId { get; set; } = "";
    public string BookId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Intro { get; set; } = "";
    public int WordCount { get; set; }
    public string LastChapter { get; set; } = "";
    public string Category { get; set; } = "";
}

public sealed class OnlineChapterInfo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public int Index { get; set; }
    public int WordCount { get; set; }
    public bool IsVip { get; set; }
}

/// <summary>一个可搜索、可拉目录、可下载正文的在线书源。</summary>
public interface IOnlineSource
{
    SourceDefinition Definition { get; }
    string Id { get; }
    string Name { get; }

    Task<IReadOnlyList<OnlineBookInfo>> SearchAsync(string keyword, int page, CancellationToken ct);
    Task<OnlineBookInfo?> GetBookInfoAsync(string bookId, CancellationToken ct);
    Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogAsync(string bookId, CancellationToken ct);
    Task<string> GetChapterTextAsync(string bookId, OnlineChapterInfo chapter, CancellationToken ct);
}
