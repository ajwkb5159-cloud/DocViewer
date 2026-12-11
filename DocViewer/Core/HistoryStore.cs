using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DocViewer.Core.Online;

namespace DocViewer.Core;

/// <summary>一本书的阅读进度快照，只记元数据，不存正文。</summary>
public sealed class HistoryEntry
{
    public string Key { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string BookId { get; set; } = "";
    public string BookPath { get; set; } = "";
    public string BookName { get; set; } = "";
    public string Author { get; set; } = "";
    public int Chapter { get; set; }
    public string ChapterTitle { get; set; } = "";
    public int Page { get; set; }
    public int TotalChapters { get; set; }
    public string Skin { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }

    [JsonIgnore]
    public bool IsOnline => SourceId.Length > 0;
}

internal sealed class HistoryConfig
{
    public int Version { get; set; } = 1;
    public List<HistoryEntry> Entries { get; set; } = new();
}

/// <summary>多书阅读历史，写入 %APPDATA%\DocViewer\history.json。</summary>
public static class HistoryStore
{
    private const int MaxEntries = 60;
    private static readonly object Gate = new();
    private static List<HistoryEntry>? _entries;

    public static IReadOnlyList<HistoryEntry> All
    {
        get
        {
            lock (Gate)
            {
                EnsureLoaded();
                return _entries!
                    .OrderByDescending(e => e.UpdatedAt)
                    .Take(MaxEntries)
                    .ToList();
            }
        }
    }

    public static HistoryEntry? Find(string key)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _entries!.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static void Touch(HistoryEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Key)) return;

        lock (Gate)
        {
            EnsureLoaded();
            var entries = _entries!;
            entry.UpdatedAt = DateTimeOffset.Now;

            var target = entries.FirstOrDefault(e =>
                e.Key.Equals(entry.Key, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                entries.Add(entry);
            }
            else
            {
                target.SourceId = entry.SourceId;
                target.BookId = entry.BookId;
                target.BookPath = entry.BookPath;
                target.BookName = entry.BookName;
                target.Author = entry.Author;
                target.Chapter = entry.Chapter;
                target.ChapterTitle = entry.ChapterTitle;
                target.Page = entry.Page;
                target.TotalChapters = entry.TotalChapters;
                target.Skin = entry.Skin;
                target.UpdatedAt = entry.UpdatedAt;
            }

            _entries = entries
                .OrderByDescending(e => e.UpdatedAt)
                .Take(MaxEntries)
                .ToList();
            SaveLocked();
        }
    }

    public static void Remove(string key)
    {
        lock (Gate)
        {
            EnsureLoaded();
            int removed = _entries!.RemoveAll(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) SaveLocked();
        }
    }

    public static void Reload()
    {
        lock (Gate)
        {
            _entries = null;
        }
    }

    public static string OnlineKey(string sourceId, string bookId)
    {
        return "online:" + (sourceId ?? "").Trim().ToLowerInvariant() + ":" + (bookId ?? "").Trim();
    }

    public static string LocalKey(string path)
    {
        return "local:" + (path ?? "").Trim().ToLowerInvariant();
    }

    private static void EnsureLoaded()
    {
        if (_entries != null) return;
        _entries = new List<HistoryEntry>();

        try
        {
            if (!File.Exists(AppPaths.HistoryFile)) return;
            var config = JsonSerializer.Deserialize<HistoryConfig>(
                File.ReadAllText(AppPaths.HistoryFile), OnlineJson.Options);
            if (config?.Entries == null) return;

            foreach (var entry in config.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) ||
                    string.IsNullOrWhiteSpace(entry.BookName)) continue;
                _entries.Add(entry);
            }
        }
        catch
        {
            _entries = new List<HistoryEntry>();
        }
    }

    private static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            var config = new HistoryConfig { Entries = _entries! };
            File.WriteAllText(AppPaths.HistoryFile,
                JsonSerializer.Serialize(config, OnlineJson.Options));
        }
        catch
        {
            // 历史写不进去不影响本次阅读
        }
    }
}
