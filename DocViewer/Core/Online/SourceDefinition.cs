using System.Text.Json;

namespace DocViewer.Core.Online;

/// <summary>一个书源的持久化配置。内置书源由程序提供接口，只有可调项会写入 sources.json。</summary>
public sealed class SourceDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "custom"; // builtin / custom
    public bool Enabled { get; set; } = true;
    public string Cookie { get; set; } = "";
    public Dictionary<string, string> Headers { get; set; } = new();
    public int RequestIntervalMs { get; set; } = 1200;
    public string Encoding { get; set; } = "auto";

    /// <summary>番茄专用：优先使用本地 fqsidecar。</summary>
    public bool UseSidecar { get; set; } = true;

    public EndpointSpec Search { get; set; } = new();
    public EndpointSpec Catalog { get; set; } = new();
    public EndpointSpec Content { get; set; } = new();

    public bool IsBuiltin => Kind.Equals("builtin", StringComparison.OrdinalIgnoreCase);

    public SourceDefinition Clone()
    {
        return JsonSerializer.Deserialize<SourceDefinition>(
            JsonSerializer.Serialize(this, OnlineJson.Options), OnlineJson.Options) ?? new SourceDefinition();
    }

    public static SourceDefinition Builtin(string id, string name, int interval, bool useSidecar = false) => new()
    {
        Id = id,
        Name = name,
        Kind = "builtin",
        Enabled = true,
        RequestIntervalMs = interval,
        UseSidecar = useSidecar
    };
}

/// <summary>自定义书源的一段接口描述。内置书源不使用这些字段。</summary>
public sealed class EndpointSpec
{
    public string Url { get; set; } = "";
    public string Method { get; set; } = "GET";
    public string Body { get; set; } = "";
    public string Format { get; set; } = "json"; // json / html / text
    public string ListPath { get; set; } = "";
    public string IdField { get; set; } = "id";
    public string TitleField { get; set; } = "title";
    public string AuthorField { get; set; } = "author";
    public string IntroField { get; set; } = "intro";
    public string WordsField { get; set; } = "words";
    public string ContentPath { get; set; } = "data.content";
    public string Regex { get; set; } = "";
    public string Encoding { get; set; } = "";
}

public sealed class SourcesConfig
{
    public int Version { get; set; } = 1;
    public List<SourceDefinition> Sources { get; set; } = new();
}

internal static class OnlineJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
