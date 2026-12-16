using System.IO;
using System.Text.Json;

namespace DocViewer.Core;

public sealed class AppState
{
    public string? BookPath { get; set; }
    public int Chapter { get; set; }
    public int Page { get; set; }
    public string Skin { get; set; } = "word";
    public double FontScale { get; set; } = 1.0;
    public double Zoom { get; set; } = 1.0;
    public bool AutoZoom { get; set; } = true;
    public bool Topmost { get; set; }

    /// <summary>上一次阅读的在线书；为空表示本地书。</summary>
    public string? OnlineSourceId { get; set; }
    public string? OnlineBookId { get; set; }
    public string? OnlineName { get; set; }

    public static string DirectoryPath => AppPaths.Root;

    public static string FilePath => AppPaths.StateFile;

    public static AppState Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppState>(File.ReadAllText(FilePath)) ?? new AppState();
        }
        catch
        {
            // 状态文件损坏就当第一次运行
        }
        return new AppState();
    }

    internal AppState Snapshot() => (AppState)MemberwiseClone();

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 存不了就算了，不影响使用
        }
    }
}

public static class Cli
{
    public static string? Book { get; private set; }
    public static string? Skin { get; private set; }
    public static string? Shot { get; private set; }
    public static string? SelfTest { get; private set; }
    public static string? Online { get; private set; }
    public static string? OnlineTest { get; private set; }
    public static string? UiTest { get; private set; }
    public static bool Library { get; private set; }

    static Cli()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--book" when i + 1 < args.Length:
                    Book = args[++i];
                    break;
                case "--skin" when i + 1 < args.Length:
                    Skin = args[++i];
                    break;
                case "--shot" when i + 1 < args.Length:
                    Shot = args[++i];
                    break;
                case "--selftest" when i + 1 < args.Length:
                    SelfTest = args[++i];
                    break;
                case "--online" when i + 1 < args.Length:
                    Online = args[++i];
                    break;
                case "--onlinetest" when i + 1 < args.Length:
                    OnlineTest = args[++i];
                    break;
                case "--uitest" when i + 1 < args.Length:
                    UiTest = args[++i];
                    break;
                case "--library":
                    Library = true;
                    break;
            }
        }
    }
}
