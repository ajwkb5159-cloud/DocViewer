using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocViewer.Core;

namespace DocViewer.Core.Online;

/// <summary>Stores official login sessions encrypted for the current Windows user. No plaintext cookies on disk.</summary>
public static class WebSessionStore
{
    private sealed class SessionFile
    {
        public int Version { get; set; } = 1;
        public string SourceId { get; set; } = "";
        public List<StoredCookie> Cookies { get; set; } = new();
    }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DocViewer.AccountSession.v1");
    private const int MaxFileBytes = 4 * 1024 * 1024;

    public static ReaderSession? Load(string sourceId)
    {
        try
        {
            string path = PathFor(sourceId);
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxFileBytes) return null;
            byte[] protectedBytes = File.ReadAllBytes(path);
            byte[] plain = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            var file = JsonSerializer.Deserialize<SessionFile>(plain, OnlineJson.Options);
            if (file == null || !file.SourceId.Equals(sourceId, StringComparison.OrdinalIgnoreCase)) return null;
            var cookies = file.Cookies
                .Where(ValidCookie)
                .Take(500)
                .ToList();
            return cookies.Count == 0 ? null : new ReaderSession(cookies);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string sourceId, ReaderSession session)
    {
        try
        {
            var file = new SessionFile
            {
                SourceId = sourceId,
                Cookies = session.Cookies.Where(ValidCookie).Take(500).ToList()
            };
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(file, OnlineJson.Options);
            byte[] protectedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(AppPaths.AccountsDir);
            string path = PathFor(sourceId);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, protectedBytes);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        catch
        {
            throw new InvalidOperationException("登录信息保存失败");
        }
    }

    public static void Delete(string sourceId)
    {
        try
        {
            string path = PathFor(sourceId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A failed cleanup must not expose the session or crash logout.
        }
    }

    private static bool ValidCookie(StoredCookie cookie)
    {
        return !string.IsNullOrWhiteSpace(cookie.Name) && cookie.Name.Length <= 256 &&
               cookie.Value.Length <= 8192 &&
               !string.IsNullOrWhiteSpace(cookie.Domain) && cookie.Domain.Length <= 256;
    }

    private static string PathFor(string sourceId)
    {
        var builder = new StringBuilder(sourceId.Length);
        foreach (char c in sourceId.ToLowerInvariant())
            builder.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        string safe = builder.Length == 0 ? "source" : builder.ToString();
        return Path.Combine(AppPaths.AccountsDir, safe + ".session");
    }
}
