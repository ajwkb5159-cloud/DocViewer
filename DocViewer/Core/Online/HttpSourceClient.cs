using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DocViewer.Core.Online;

/// <summary>在线书源共用的 HTTP 客户端：统一 UA、超时、重试、编码识别和常用加解密。</summary>
public static class HttpSourceClient
{
    private const int MaxResponseBytes = 20 * 1024 * 1024;

    private static readonly HttpClient Client = CreateClient();

    public const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            ConnectTimeout = TimeSpan.FromSeconds(12)
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
    }

    public static Task<string> GetTextAsync(string url, SourceDefinition def, string? referer,
        CancellationToken ct, string? encoding = null)
    {
        return SendTextAsync(HttpMethod.Get, url, null, null, def, referer, ct, encoding ?? def.Encoding);
    }

    public static Task<string> PostFormAsync(string url, string form, SourceDefinition def, string? referer,
        CancellationToken ct, string? encoding = null)
    {
        return SendTextAsync(HttpMethod.Post, url, form, "application/x-www-form-urlencoded", def, referer, ct,
            encoding ?? def.Encoding);
    }

    public static Task<string> PostJsonAsync(string url, string json, SourceDefinition def, string? referer,
        CancellationToken ct, string? encoding = null)
    {
        return SendTextAsync(HttpMethod.Post, url, json, "application/json; charset=utf-8", def, referer, ct,
            encoding ?? def.Encoding);
    }

    public static async Task<byte[]> GetBytesAsync(string url, SourceDefinition def, string? referer,
        CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, url, null, null, def, referer, ct).ConfigureAwait(false);
        return await ReadLimitedAsync(response, ct).ConfigureAwait(false);
    }

    private static async Task<string> SendTextAsync(HttpMethod method, string url, string? body,
        string? contentType, SourceDefinition def, string? referer, CancellationToken ct, string? encoding)
    {
        using var response = await SendAsync(method, url, body, contentType, def, referer, ct).ConfigureAwait(false);
        byte[] bytes = await ReadLimitedAsync(response, ct).ConfigureAwait(false);
        return TextDecoder.Decode(bytes, encoding);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? body,
        string? contentType, SourceDefinition def, string? referer, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("书源接口地址必须是 http/https：" + url);

        Exception? last = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(method, uri);
                if (body != null)
                {
                    request.Content = new StringContent(body, Encoding.UTF8,
                        contentType ?? "application/x-www-form-urlencoded");
                }

                request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
                if (!string.IsNullOrWhiteSpace(referer))
                    request.Headers.TryAddWithoutValidation("Referer", referer);

                foreach (var pair in def.Headers)
                {
                    if (pair.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                    if (pair.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                        pair.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase) ||
                        pair.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                        request.Headers.Remove(pair.Key);
                    request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                }

                if (!string.IsNullOrWhiteSpace(def.Cookie))
                    request.Headers.TryAddWithoutValidation("Cookie", def.Cookie);

                var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                    return response;

                int status = (int)response.StatusCode;
                string snippet = await ReadErrorSnippetAsync(response, ct).ConfigureAwait(false);
                response.Dispose();

                if ((status == 429 || status >= 500) && attempt < 2)
                {
                    await Task.Delay(600 * (attempt + 1), ct).ConfigureAwait(false);
                    continue;
                }

                throw new HttpRequestException($"接口返回 HTTP {status}{(snippet.Length > 0 ? "：" + snippet : "")}");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                last = new TimeoutException("接口请求超时");
            }
            catch (HttpRequestException ex)
            {
                last = ex;
                if (attempt < 2)
                    await Task.Delay(600 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }

        throw last ?? new HttpRequestException("接口请求失败");
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        long? length = response.Content.Headers.ContentLength;
        if (length is > MaxResponseBytes)
            throw new InvalidOperationException("接口返回内容过大，已中止");

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            memory.Write(buffer, 0, read);
            if (memory.Length > MaxResponseBytes)
                throw new InvalidOperationException("接口返回内容过大，已中止");
        }
        return memory.ToArray();
    }

    private static async Task<string> ReadErrorSnippetAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            byte[] bytes = await ReadLimitedAsync(response, ct).ConfigureAwait(false);
            string text = TextDecoder.Decode(bytes).Trim();
            if (text.Length > 200) text = text[..200];
            return text.Replace('\r', ' ').Replace('\n', ' ');
        }
        catch
        {
            return "";
        }
    }

    public static JsonDocument ParseJson(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            string trimmed = text.TrimStart();
            throw new InvalidOperationException("接口返回的不是 JSON：" +
                                                (trimmed.Length > 120 ? trimmed[..120] : trimmed));
        }
    }

    public static string Md5Hex(string input)
    {
        return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    public static string AesCbcDecryptBase64(string base64, string key)
    {
        return Encoding.UTF8.GetString(AesCbcDecryptBytes(base64, key));
    }

    public static byte[] AesCbcDecryptBytes(string base64, string key)
    {
        byte[] raw = Convert.FromBase64String(base64);
        if (raw.Length <= 16) throw new InvalidOperationException("加密内容长度不足");

        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.IV = raw.AsSpan(0, 16).ToArray();

        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(raw, 16, raw.Length - 16);
    }

    public static string UrlEncode(string value) => Uri.EscapeDataString(value ?? "");
}
