namespace DocViewer.Core.Online;

/// <summary>书库/榜单里的一个栏目，例如「男频大热榜」「免费书库」。</summary>
public sealed class DiscoverSection
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool SupportsPaging { get; init; } = true;
}

/// <summary>内置书源可选的「书库/榜单」能力；自定义书源不实现。</summary>
public interface IDiscoverSource
{
    Task<IReadOnlyList<DiscoverSection>> GetSectionsAsync(CancellationToken ct);
    Task<IReadOnlyList<OnlineBookInfo>> GetSectionBooksAsync(string sectionId, int page, CancellationToken ct);
}
