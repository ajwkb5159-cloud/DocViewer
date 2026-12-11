using System.Text.Json;

namespace DocViewer.Core.Online;

/// <summary>极简 JSON 路径：data.books、data.books[*]、data.book.id 这一层足够书源用。</summary>
public static class JsonPath
{
    public static IReadOnlyList<JsonElement> Select(JsonElement root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new List<JsonElement> { root };
        var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var current = new List<JsonElement> { root };
        foreach (string segment in segments)
        {
            var next = new List<JsonElement>();
            foreach (var element in current)
                SelectSegment(element, segment, next);
            current = next;
            if (current.Count == 0) break;
        }

        // data.books / data.chapters 这类列表路径，最终取到数组时自动展开成元素。
        if (current.Count == 1 && current[0].ValueKind == JsonValueKind.Array)
            return current[0].EnumerateArray().ToList();

        return current;
    }

    private static void SelectSegment(JsonElement element, string segment, List<JsonElement> output)
    {
        string name = segment;
        int bracket = segment.IndexOf('[');
        string? indexPart = null;
        if (bracket >= 0)
        {
            name = segment[..bracket];
            int end = segment.IndexOf(']', bracket);
            if (end > bracket) indexPart = segment[(bracket + 1)..end];
        }

        IEnumerable<JsonElement> source;
        if (name.Length == 0)
        {
            source = new[] { element };
        }
        else if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var prop))
        {
            source = new[] { prop };
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            source = element.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out _))
                .Select(e => e.GetProperty(name));
        }
        else
        {
            return;
        }

        foreach (var item in source)
        {
            if (indexPart == null)
            {
                output.Add(item);
            }
            else if (item.ValueKind == JsonValueKind.Array)
            {
                if (indexPart == "*")
                {
                    output.AddRange(item.EnumerateArray());
                }
                else if (int.TryParse(indexPart, out int index))
                {
                    var array = item.EnumerateArray().ToList();
                    if (index >= 0 && index < array.Count) output.Add(array[index]);
                }
            }
        }
    }

    public static string GetString(JsonElement element, string path)
    {
        var values = Select(element, path);
        if (values.Count == 0) return "";
        var value = values[0];
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => ""
        };
    }

    public static string GetFirstString(JsonElement element, params string[] paths)
    {
        foreach (string path in paths)
        {
            string value = GetString(element, path);
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return "";
    }

    public static int GetInt(JsonElement element, string path)
    {
        string text = GetString(element, path);
        return int.TryParse(text, out int value) ? value : 0;
    }

    public static bool GetBool(JsonElement element, string path)
    {
        var values = Select(element, path);
        if (values.Count == 0) return false;
        var value = values[0];
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => value.TryGetInt32(out int number) && number != 0,
            JsonValueKind.String => value.GetString() is "true" or "1",
            _ => false
        };
    }
}
