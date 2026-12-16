using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace DocViewer.Core.Online;

/// <summary>
/// 可选的本机 fqsidecar.exe 客户端。sidecar 只监听 127.0.0.1，用来读取番茄 App 协议下的
/// 免费章节全文（网页端第 10 章以后只给试读）。
/// </summary>
public sealed class SidecarClient
{
    public static SidecarClient Instance { get; } = new();

    // First use may perform device registration >20s; keep room for retry and web fallback.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private const long CooldownMs = 60_000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private StreamWriter? _stdin;
    private string _token = "";
    private int _port;
    private string _lastError = "";
    private long _cooldownUntil;

    public bool IsAvailable => FindExe() != null;
    public bool IsRunning => _process is { HasExited: false };
    public string LastError => _lastError;
    public bool InCooldown => Environment.TickCount64 < Volatile.Read(ref _cooldownUntil);

    public void ClearFailureCooldown()
    {
        Volatile.Write(ref _cooldownUntil, 0);
        if (_lastError == "sidecar 暂不可用") _lastError = "";
    }

    public async Task<bool> EnsureStartedAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (InCooldown)
            {
                _lastError = "sidecar 暂不可用";
                return false;
            }
            // Process liveness is enough here; a wedged process is handled by request failure and cooldown.
            if (_process is { HasExited: false } && _port > 0)
                return true;

            StopLocked();

            string? exe = FindExe();
            if (exe == null)
            {
                _lastError = "未找到 Tools\\fqsidecar.exe";
                return false;
            }

            _port = RandomNumberGenerator.GetInt32(20000, 30000);
            _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

            var info = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--port {_port} --data-dir \"{AppPaths.SidecarDataDir}\" " +
                            $"--parent-pid {Environment.ProcessId} --idle-ms 600000",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.Environment["FQ_TOKEN"] = _token;

            try
            {
                Directory.CreateDirectory(AppPaths.SidecarDataDir);
                _process = Process.Start(info);
                if (_process == null)
                {
                    _lastError = "sidecar 启动失败";
                    return false;
                }

                _stdin = _process.StandardInput;
                _ = _process.StandardOutput.ReadToEndAsync();
                _ = _process.StandardError.ReadToEndAsync();

                for (int i = 0; i < 48; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_process.HasExited)
                    {
                        _lastError = "sidecar 已退出";
                        StopLocked();
                        return false;
                    }
                    if (await IsHealthyAsync(ct).ConfigureAwait(false))
                    {
                        _lastError = "";
                        return true;
                    }
                    await Task.Delay(250, ct).ConfigureAwait(false);
                }

                _lastError = "sidecar 启动超时";
                StopLocked();
                return false;
            }
            catch (Exception ex)
            {
                _lastError = "sidecar 启动失败：" + ex.Message;
                StopLocked();
                return false;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> GetChapterTextAsync(string chapterId, CancellationToken ct)
    {
        if (InCooldown) throw new InvalidOperationException("sidecar 暂不可用");
        try
        {
            return await GetChapterOnceAsync(chapterId, ct).ConfigureAwait(false);
        }
        catch (SidecarUpstreamException)
        {
            // 设备档案失效时 sidecar 会返回 UPSTREAM_TIMEOUT / 空响应；清掉档案重注册一次。
            ResetProfile();
            try
            {
                return await GetChapterOnceAsync(chapterId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Stop();
                MarkCooldown("sidecar 请求超时");
                throw new TimeoutException("sidecar 请求超时");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Stop();
                MarkCooldown(ex.Message);
                throw;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Stop();
            MarkCooldown("sidecar 请求超时");
            throw new TimeoutException("sidecar 请求超时");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Stop();
            MarkCooldown(ex.Message);
            throw;
        }
    }

    private void MarkCooldown(string message)
    {
        Volatile.Write(ref _cooldownUntil, Environment.TickCount64 + CooldownMs);
        if (!string.IsNullOrWhiteSpace(message)) _lastError = message;
    }

    private async Task<string> GetChapterOnceAsync(string chapterId, CancellationToken ct)
    {
        if (!await EnsureStartedAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException(_lastError);

        string url = $"http://127.0.0.1:{_port}/chapter/{HttpSourceClient.UrlEncode(chapterId)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("X-FQ-Token", _token);
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode == 502 &&
                (text.Contains("UPSTREAM_TIMEOUT", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("EOF", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("JSON", StringComparison.OrdinalIgnoreCase)))
                throw new SidecarUpstreamException(text);

            throw new InvalidOperationException($"sidecar 返回 HTTP {(int)response.StatusCode}：{Short(text)}");
        }

        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var error))
            throw new InvalidOperationException("sidecar：" + Short(error.ToString()));

        var paragraphs = new List<string>();
        if (root.TryGetProperty("paragraphs", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string? line = item.GetString();
                    if (!string.IsNullOrWhiteSpace(line)) paragraphs.Add(line);
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    string line = JsonPath.GetFirstString(item, "text", "content");
                    if (!string.IsNullOrWhiteSpace(line)) paragraphs.Add(line);
                }
            }
        }

        if (paragraphs.Count == 0)
        {
            string content = JsonPath.GetFirstString(root, "content", "text");
            if (!string.IsNullOrWhiteSpace(content))
                paragraphs.AddRange(ContentParser.ToParagraphs(content, isHtml: false));
        }

        if (paragraphs.Count == 0)
            throw new InvalidOperationException("sidecar 返回的正文为空");

        return string.Join("\n", paragraphs);
    }

    private sealed class SidecarUpstreamException : Exception
    {
        public SidecarUpstreamException(string message) : base(message)
        {
        }
    }

    private void ResetProfile()
    {
        Stop();
        try
        {
            if (Directory.Exists(AppPaths.SidecarDataDir))
                Directory.Delete(AppPaths.SidecarDataDir, recursive: true);
        }
        catch
        {
            // 档案删不掉就下次再试
        }
    }

    public void Stop()
    {
        _gate.Wait();
        try
        {
            StopLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopLocked()
    {
        try
        {
            _stdin?.Dispose();
            _stdin = null;
        }
        catch
        {
            // ignore
        }

        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            _process?.Dispose();
            _process = null;
        }
    }

    private async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"http://127.0.0.1:{_port}/health");
            request.Headers.TryAddWithoutValidation("X-FQ-Token", _token);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindExe()
    {
        string[] candidates =
        {
            Path.Combine(AppPaths.ToolsDir, "fqsidecar.exe"),
            Path.Combine(AppContext.BaseDirectory, "fqsidecar.exe"),
            Path.Combine(AppPaths.Root, "tools", "fqsidecar.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string Short(string text)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length > 160 ? text[..160] : text;
    }
}
