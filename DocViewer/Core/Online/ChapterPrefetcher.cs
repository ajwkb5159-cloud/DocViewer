using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DocViewer.Core.Online;

/// <summary>
/// 内存章节预取：以当前章为中心，按 +1/-1/+2/-2/+3/-3 的顺序，
/// 单线程逐章缓存未读章节。只在 UI 线程上提交正文（HTTP/解析在后台线程），
/// 不写磁盘；换书或关软件后立即取消并清空。
/// </summary>
public sealed class ChapterPrefetcher : IDisposable
{
    private static readonly int[] Offsets = { 1, -1, 2, -2, 3, -3 };

    private readonly Book _book;
    private readonly Func<Book, int, CancellationToken, Task<OnlineChapterResult>> _fetch;
    private readonly int _intervalMs;
    private readonly CancellationTokenSource _session = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<int> _failed = new();
    private readonly object _stateLock = new();
    private readonly Task _worker;

    private int _center = -1;
    private int _foreground;
    private int _paused;
    private int _currentIndex = -1;
    private Task<OnlineChapterResult>? _currentTask;
    private CancellationTokenSource? _currentRequest;
    private bool _disposed;

    public ChapterPrefetcher(Book book,
        Func<Book, int, CancellationToken, Task<OnlineChapterResult>> fetch, int intervalMs)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        _fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
        _intervalMs = Math.Max(0, intervalMs);
        _worker = RunAsync();
    }

    /// <summary>预取工作循环结束（取消后用于测试等待）。</summary>
    public Task Completion => _worker;

    public int Center => Volatile.Read(ref _center);

    /// <summary>章节变化时更新中心；worker 会按新窗口补齐未缓存章。</summary>
    public void UpdateWindow(int center)
    {
        if (_disposed || center < 0 || center >= _book.Chapters.Count) return;
        Volatile.Write(ref _center, center);
        Wake();
    }

    /// <summary>如果这一章正在预取，返回同一个请求，前台可以复用而不是重复拉取。</summary>
    public Task<OnlineChapterResult>? GetInFlight(int index)
    {
        lock (_stateLock)
        {
            if (_currentIndex != index || _currentTask == null || _currentTask.IsCompleted)
                return null;
            return _currentTask;
        }
    }

    /// <summary>前台加载前暂停预取，并取消正在取的那一章；最多等 3 秒闸门。</summary>
    public async Task PauseAsync()
    {
        Interlocked.Increment(ref _foreground);
        Volatile.Write(ref _paused, 1);

        CancellationTokenSource? current;
        lock (_stateLock) current = _currentRequest;
        try
        {
            current?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }

        bool entered = await _gate.WaitAsync(TimeSpan.FromSeconds(3));
        if (entered) _gate.Release();
    }

    /// <summary>前台加载结束后恢复预取。</summary>
    public void Resume()
    {
        int remaining = Interlocked.Decrement(ref _foreground);
        if (remaining > 0) return;
        if (remaining < 0) Interlocked.Exchange(ref _foreground, 0);
        Volatile.Write(ref _paused, 0);
        Wake();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _session.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }

        CancellationTokenSource? current;
        lock (_stateLock) current = _currentRequest;
        try
        {
            current?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }

        Wake();
    }

    /// <summary>关闭/换书时清空当前在线书已经缓存的全部正文。</summary>
    public static void ClearLoadedChapters(Book book)
    {
        if (!book.IsOnline) return;

        foreach (var chapter in book.Chapters)
        {
            chapter.IsLoaded = false;
            chapter.Paragraphs = new List<Paragraph>();
            chapter.LoadError = "";
            chapter.IsUnavailable = false;
        }
        book.Recount();
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0) _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // 已经有人唤醒
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }
    }

    private async Task RunAsync()
    {
        var ct = _session.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Volatile.Read(ref _paused) != 0)
                {
                    await WaitWakeAsync(ct);
                    continue;
                }

                int? next = PickNext();
                if (next == null)
                {
                    await WaitWakeAsync(ct);
                    continue;
                }

                using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
                lock (_stateLock)
                {
                    _currentIndex = next.Value;
                    _currentRequest = request;
                }

                try
                {
                    await _gate.WaitAsync(ct);
                    try
                    {
                        if (Volatile.Read(ref _paused) != 0 || request.IsCancellationRequested)
                            continue;

                        Task<OnlineChapterResult> task = _fetch(_book, next.Value, request.Token);
                        lock (_stateLock) _currentTask = task;

                        OnlineChapterResult result;
                        try
                        {
                            result = await task;
                        }
                        finally
                        {
                            lock (_stateLock) _currentTask = null;
                        }

                        // 取消/关闭时结果一律不提交；七猫、番茄可能把取消包装成普通失败
                        if (request.IsCancellationRequested || ct.IsCancellationRequested)
                            continue;

                        if (result.Ok)
                            Apply(next.Value, result);
                        else
                            _failed.Add(next.Value);
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    // 暂停/关闭取消的章节不算失败，下次进入窗口还会再试
                }
                catch
                {
                    _failed.Add(next.Value);
                }
                finally
                {
                    lock (_stateLock)
                    {
                        _currentIndex = -1;
                        _currentTask = null;
                        _currentRequest = null;
                    }
                }

                if (ct.IsCancellationRequested) break;
                if (_intervalMs > 0)
                    await Task.Delay(_intervalMs, ct);
                else
                    await Task.Yield();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 预取是尽力而为，任何意外都不能让工作循环退出
                try
                {
                    await Task.Delay(200, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task WaitWakeAsync(CancellationToken ct)
    {
        try
        {
            await _wake.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // 关闭/换书
        }
    }

    private int? PickNext()
    {
        int center = Volatile.Read(ref _center);
        if (center < 0 || center >= _book.Chapters.Count) return null;

        var definition = SourceStore.Find(_book.SourceId);
        if (definition is { Enabled: false }) return null;

        foreach (int offset in Offsets)
        {
            int index = center + offset;
            if (index < 0 || index >= _book.Chapters.Count) continue;
            if (_book.Chapters[index].IsLoaded) continue;
            if (_failed.Contains(index)) continue;
            return index;
        }
        return null;
    }

    private void Apply(int index, OnlineChapterResult result)
    {
        var chapter = _book.Chapters[index];
        chapter.Paragraphs = result.Paragraphs;
        chapter.IsLoaded = true;
        chapter.LoadError = "";
        chapter.IsUnavailable = false;
        _book.Recount();
    }
}
