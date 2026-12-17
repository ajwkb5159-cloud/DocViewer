using System.IO;
using System.Text.Json;

namespace DocViewer.Core.Online;

/// <summary>书源配置的读写与内置书源合并。</summary>
public static class SourceStore
{
    private static readonly object Gate = new();
    private static List<SourceDefinition>? _all;

    public static IReadOnlyList<SourceDefinition> All
    {
        get
        {
            lock (Gate)
            {
                EnsureLoaded();
                return _all!;
            }
        }
    }

    public static IReadOnlyList<SourceDefinition> Custom
    {
        get
        {
            lock (Gate)
            {
                EnsureLoaded();
                return _all!.Where(s => !s.IsBuiltin).ToList();
            }
        }
    }

    public static SourceDefinition? Find(string id)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _all!.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static void Reload()
    {
        lock (Gate)
        {
            _all = null;
        }
    }

    public static void Update(SourceDefinition definition)
    {
        lock (Gate)
        {
            EnsureLoaded();
            int index = _all!.FindIndex(s => s.Id.Equals(definition.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                if (_all[index].IsBuiltin)
                {
                    var target = _all[index];
                    target.Enabled = definition.Enabled;
                    target.Cookie = "";
                    target.Headers = SanitizeBuiltinHeaders(definition.Headers);
                    target.RequestIntervalMs = Math.Clamp(definition.RequestIntervalMs, 200, 60000);
                    target.UseSidecar = definition.UseSidecar;
                }
                else
                {
                    definition.Kind = "custom";
                    _all[index] = definition;
                }
            }
            else
            {
                definition.Kind = "custom";
                _all.Add(definition);
            }
            SaveLocked();
        }
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            EnsureLoaded();
            var item = _all!.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item == null || item.IsBuiltin) return;
            _all!.Remove(item);
            SaveLocked();
        }
    }

    public static SourceDefinition CreateCustom()
    {
        return new SourceDefinition
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..10],
            Name = "新书源",
            Kind = "custom",
            Enabled = true,
            RequestIntervalMs = 1200,
            Search = new EndpointSpec { Format = "json", ListPath = "data.books", IdField = "id", TitleField = "title" },
            Catalog = new EndpointSpec { Format = "json", ListPath = "data.chapters", IdField = "id", TitleField = "title" },
            Content = new EndpointSpec { Format = "json", ContentPath = "data.content" }
        };
    }

    private static void EnsureLoaded()
    {
        if (_all != null) return;

        var builtins = new List<SourceDefinition>
        {
            SourceDefinition.Builtin("qimao", "七猫小说", 1200),
            SourceDefinition.Builtin("fanqie", "番茄小说", 1500, useSidecar: true),
            SourceDefinition.Builtin("zongheng", "纵横小说", 1200),
            SourceDefinition.Builtin("qidian", "起点中文网", 1200)
        };

        SourcesConfig? config = null;
        try
        {
            if (File.Exists(AppPaths.SourcesFile))
            {
                config = JsonSerializer.Deserialize<SourcesConfig>(
                    File.ReadAllText(AppPaths.SourcesFile), OnlineJson.Options);
            }
        }
        catch
        {
            // 配置损坏时回退到内置书源
        }

        if (config?.Sources is { Count: > 0 })
        {
            foreach (var saved in config.Sources)
            {
                if (string.IsNullOrWhiteSpace(saved.Id) || string.IsNullOrWhiteSpace(saved.Name)) continue;
                var builtin = builtins.FirstOrDefault(b => b.Id.Equals(saved.Id, StringComparison.OrdinalIgnoreCase));
                if (builtin != null)
                {
                    builtin.Enabled = saved.Enabled;
                    // Built-in sessions use the encrypted account store; never keep legacy plaintext cookies.
                    builtin.Cookie = "";
                    builtin.Headers = SanitizeBuiltinHeaders(saved.Headers);
                    builtin.RequestIntervalMs = saved.RequestIntervalMs > 0 ? saved.RequestIntervalMs : builtin.RequestIntervalMs;
                    builtin.UseSidecar = saved.UseSidecar;
                }
                else
                {
                    saved.Kind = "custom";
                    saved.RequestIntervalMs = Math.Clamp(saved.RequestIntervalMs, 200, 60000);
                    builtins.Add(saved);
                }
            }
        }

        _all = builtins;
        SaveLocked();
    }

    private static Dictionary<string, string> SanitizeBuiltinHeaders(Dictionary<string, string>? headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (headers == null) return result;
        foreach (var pair in headers)
        {
            if (pair.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) continue;
            result[pair.Key] = pair.Value;
        }
        return result;
    }

    private static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            var config = new SourcesConfig { Sources = _all! };
            File.WriteAllText(AppPaths.SourcesFile,
                JsonSerializer.Serialize(config, OnlineJson.Options));
        }
        catch
        {
            // 配置写不进去不影响本次运行
        }
    }
}
