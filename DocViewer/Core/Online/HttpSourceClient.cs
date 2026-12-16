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

    private static readonly HttpClient Client = CreateClient(autoRedirect: true);
    private static readonly HttpClient SessionClient = CreateClient(autoRedirect: false);

    public const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static HttpClient CreateClient(bool autoRedirect)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = autoRedirect,
            MaxAutomaticRedirections = 5,
            ConnectTimeout = TimeSpan.FromSeconds(12)
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
    }

    public static Task<string> GetTextAsync(string url, SourceDefinition def, string? referer,
        CancellationToken ct, string? encoding = null, TimeSpan? deadline = null, int maxAttempts = 3,
        ReaderSession? session = null)
    {
        return SendTextAsync(HttpMethod.Get, url, null, null, def, referer, ct, encoding ?? def.Encoding,
            deadline, maxAttempts, session);
    }

    public static Task<string> PostFormAsync(string url, string form, SourceDefinition def, string? referer,
        CancellationToken ct, string? encoding = null, TimeSpan? deadline = null, int maxAttempts = 3,
        ReaderSession? session = null)
    {
        return SendTextAsync(HttpMethod.Post, url, form, "application/x-www-form-urlencoded", def, referer, ct,
            encoding ?? def.Encoding, deadline, maxAttempts, session);
    }

    public static Task<string> PostJsonAsync(string url, string json, SourceDefinition def, string? referer,
        CancellationToken ct, string? encoding = null, TimeSpan? deadline = null, int maxAttempts = 3,
        ReaderSession? session = null)
    {
        return SendTextAsync(HttpMethod.Post, url, json, "application/json; charset=utf-8", def, referer, ct,
            encoding ?? def.Encoding, deadline, maxAttempts, session);
    }

    public static async Task<byte[]> GetBytesAsync(string url, SourceDefinition def, string? referer,
        CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, url, null, null, def, referer, ct,
            null, 3, null).ConfigureAwait(false);
        return await ReadLimitedAsync(response, ct).ConfigureAwait(false);
    }

    private static async Task<string> SendTextAsync(HttpMethod method, string url, string? body,
        string? contentType, SourceDefinition def, string? referer, CancellationToken ct, string? encoding,
        TimeSpan? deadline, int maxAttempts, ReaderSession? session)
    {
        using var response = await SendAsync(method, url, body, contentType, def, referer, ct,
            deadline, maxAttempts, session).ConfigureAwait(false);
        byte[] bytes = await ReadLimitedAsync(response, ct).ConfigureAwait(false);
        return TextDecoder.Decode(bytes, encoding);
    }

    private static HttpRequestMessage BuildRequest(HttpMethod method, Uri uri, string? body,
        string? contentType, SourceDefinition def, string? referer, ReaderSession? session)
    {
        var request = new HttpRequestMessage(method, uri);
        if (body != null)
        {
            request.Content = new StringContent(body, Encoding.UTF8,
                contentType ?? "application/x-www-form-urlencoded");
        }

        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");

        foreach (var pair in def.Headers)
        {
            if (pair.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
            if (pair.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                request.Headers.Remove(pair.Key);
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }

        // The caller-specific referer is more accurate than a root URL left in source headers.
        if (!string.IsNullOrWhiteSpace(referer))
        {
            request.Headers.Remove("Referer");
            request.Headers.TryAddWithoutValidation("Referer", referer);
        }

        if (session != null)
        {
            string cookie = session.CookieHeader(uri);
            if (!string.IsNullOrWhiteSpace(cookie))
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }
        else if (!string.IsNullOrWhiteSpace(def.Cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", def.Cookie);
        }

        return request;
    }

    private static async Task<HttpResponseMessage> SendSessionAsync(HttpMethod method, string? body,
        string? contentType, Uri uri, SourceDefinition def, string? referer, ReaderSession session,
        CancellationToken ct)
    {
        // Never let the shared auto-redirecting client forward a session Cookie to another host.
        for (int hop = 0; hop < 6; hop++)
        {
            using var request = BuildRequest(method, uri, body, contentType, def, referer, session);
            var response = await SessionClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            int status = (int)response.StatusCode;
            bool redirect = status is 301 or 302 or 303 or 307 or 308;
            if (!redirect || response.Headers.Location is not { } location)
                return response;

            var next = new Uri(uri, location);
            if (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps)
            {
                response.Dispose();
                throw new HttpRequestException("接口重定向地址无效");
            }

            if (status != 307 && status != 308 && method != HttpMethod.Get && method != HttpMethod.Head)
            {
                method = HttpMethod.Get;
                body = null;
                contentType = null;
            }
            response.Dispose();
            uri = next;
        }
        throw new HttpRequestException("接口重定向次数过多");
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? body,
        string? contentType, SourceDefinition def, string? referer, CancellationToken ct,
        TimeSpan? deadline, int maxAttempts, ReaderSession? session)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("书源接口地址必须是 http/https：" + url);

        int attempts = Math.Clamp(maxAttempts, 1, 5);
        using var budget = deadline.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : null;
        if (budget != null) budget.CancelAfter(deadline!.Value);
        CancellationToken token = budget?.Token ?? ct;

        try
        {
            Exception? last = null;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                bool retryable = true;
                try
                {
                    HttpResponseMessage response;
                    if (session == null)
                    {
                        using var request = BuildRequest(method, uri, body, contentType, def, referer, null);
                        response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        response = await SendSessionAsync(method, body, contentType, uri, def, referer, session,
                            token).ConfigureAwait(false);
                    }

                    if (response.IsSuccessStatusCode)
                        return response;

                    int status = (int)response.StatusCode;
                    string snippet = await ReadErrorSnippetAsync(response, token).ConfigureAwait(false);
                    response.Dispose();
                    last = new HttpRequestException(
                        $"接口返回 HTTP {status}{(snippet.Length > 0 ? "：" + snippet : "")}");
                    retryable = status == 429 || status >= 500;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    last = new TimeoutException("接口请求超时");
                    retryable = true;
                }
                catch (HttpRequestException ex)
                {
                    last = ex;
                    retryable = true;
                }

                if (!retryable || attempt + 1 >= attempts)
                    break;
                await Task.Delay(600 * (attempt + 1), token).ConfigureAwait(false);
            }

            throw last ?? new HttpRequestException("接口请求失败");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("接口请求超时");
        }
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
