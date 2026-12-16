using System.IO;

namespace DocViewer.Core;

/// <summary>
/// 所有可写数据的根目录。默认 %APPDATA%\DocViewer；
/// 命令行 --data-dir 或环境变量 DOCVIEWER_DATA_DIR 可以重定向（测试隔离用）。
/// </summary>
public static class AppPaths
{
    public static string Root { get; }

    public static string StateFile => Path.Combine(Root, "state.json");
    public static string SourcesFile => Path.Combine(Root, "sources.json");
    public static string HistoryFile => Path.Combine(Root, "history.json");
    public static string OnlineDir => Path.Combine(Root, "online");
    public static string AccountsDir => Path.Combine(Root, "accounts");
    public static string SidecarDataDir => Path.Combine(Root, "sidecar");

    /// <summary>与 exe 同目录的 Tools 文件夹（sidecar 等）。</summary>
    public static string ToolsDir => Path.Combine(AppContext.BaseDirectory, "Tools");

    static AppPaths()
    {
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DocViewer");

        string? env = Environment.GetEnvironmentVariable("DOCVIEWER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            root = env;

        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                root = args[++i];
                break;
            }
        }

        try
        {
            Root = Path.GetFullPath(root);
        }
        catch
        {
            Root = root;
        }
    }

    public static void Ensure()
    {
        Directory.CreateDirectory(Root);
    }
}
