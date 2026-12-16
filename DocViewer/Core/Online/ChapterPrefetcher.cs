namespace DocViewer.Core.Online;

/// <summary>One UI-context worker per open book. Foreground requests join/promote a running fetch.</summary>
public sealed class ChapterPrefetcher : IDisposable
{
    private const int MaxChapters = 12;
    private const long MaxBytes = 16 * 1024 * 1024;
    private static readonly int[] Order = { 1, -1, 2, 3, -2, -3 };
    private readonly Book _book;
    private readonly Func<Book, int, CancellationToken, Task<OnlineChapterResult>> _fetch;
    private readonly int _interval;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Dictionary<int, (long Stamp, long Bytes)> _resident = new();
    private readonly Dictionary<int, (OnlineChapterResult Result, long Until)> _blocked = new();
    private CancellationTokenSource? _active;
    private int _running = -1, _wanted = -1, _direction = 1, _paused;
    private long _stamp, _bytes, _nextStart;
    private TaskCompletionSource<OnlineChapterResult>? _demand;
    private bool _disposed;
    private bool _budgetFull;

    public int Center { get; private set; } = -1;
    public Task Completion { get; }
    public long ResidentBytes => _bytes;
    public event Action<int>? Loaded;
    public event Action<int>? Evicted;

    public ChapterPrefetcher(Book book, Func<Book, int, CancellationToken, Task<OnlineChapterResult>> fetch,
        int intervalMs)
    {
        _book = book;
        _fetch = fetch;
        _interval = Math.Max(0, intervalMs);
        book.Recount();
        for (int i = 0; i < book.Chapters.Count; ++i)
            if (book.Chapters[i].IsLoaded) Track(i);
        Completion = RunAsync();
    }

    public void UpdateWindow(int center, int direction = 0)
    {
        if (_disposed || (uint)center >= _book.Chapters.Count) return;
        if (direction != 0) _direction = Math.Sign(direction);
        if (Center != center) _budgetFull = false;
        Center = center;
        if (_resident.TryGetValue(center, out var current)) _resident[center] = (++_stamp, current.Bytes);
        if (_wanted < 0 && _running >= 0 && Math.Abs(_running - center) > 3) _active?.Cancel();
        Trim(center);
        Wake();
    }

    public Task<OnlineChapterResult> RequireAsync(int index, bool retry = false)
    {
        if (_disposed) return Task.FromCanceled<OnlineChapterResult>(new CancellationToken(true));
        if (_wanted == index && _demand != null) return _demand.Task;
        CancelDemand();
        if (retry)
        {
            _blocked.Remove(index);
            SidecarClient.Instance.ClearFailureCooldown();
        }
        if (!retry && _book.Chapters[index].IsLoaded)
            return Task.FromResult(OnlineChapterResult.Success(_book.Chapters[index].Paragraphs));
        if (Blocked(index, out var error)) return Task.FromResult(error!);
        _wanted = index;
        _demand = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = _demand.Task;
        if (_running != index) _active?.Cancel();
        Wake();
        return task;
    }

    public void CancelDemand()
    {
        if (_demand == null) return;
        _demand.TrySetCanceled();
        _demand = null;
        _wanted = -1;
        _active?.Cancel();
    }

    public Task PauseAsync()
    {
        _paused++;
        if (_wanted < 0) _active?.Cancel();
        return Task.CompletedTask;
    }

    public void Resume()
    {
        if (_paused > 0) _paused--;
        Wake();
    }

    private void Wake()
    {
        if (!_disposed && _wake.CurrentCount == 0) _wake.Release();
    }

    private bool Blocked(int index, out OnlineChapterResult? error)
    {
        error = null;
        if (!_blocked.TryGetValue(index, out var item)) return false;
        if (Environment.TickCount64 < item.Until) { error = item.Result; return true; }
        _blocked.Remove(index);
        return false;
    }

    private int PickNext()
    {
        if (_wanted >= 0) return _wanted;
        if (_paused > 0 || Center < 0 || _budgetFull ||
            SourceStore.Find(_book.SourceId) is { Enabled: false }) return -1;
        foreach (int offset in Order)
        {
            int i = Center + offset * _direction;
            if ((uint)i >= _book.Chapters.Count || _book.Chapters[i].IsLoaded) continue;
            // Never feed the reader past a chapter whose fetch failed or proved incomplete.
            // Catalog VIP flags are hints; the source's actual fetch result is authoritative.
            bool allowed = true;
            for (int j = Center + Math.Sign(i - Center); ; j += Math.Sign(i - Center))
            {
                var ch = _book.Chapters[j];
                if (!ch.IsLoaded && Blocked(j, out _)) { allowed = false; break; }
                if (j == i) break;
            }
            if (allowed) return i;
        }
        return -1;
    }

    private async Task RunAsync()
    {
        var stop = _lifetime.Token;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (PickNext() < 0) { await _wake.WaitAsync(stop); continue; }
                if (_wanted < 0)
                {
                    long remaining = _nextStart - Environment.TickCount64;
                    if (remaining > 0) await WaitBackgroundSlotAsync(remaining, stop);
                }
                int i = PickNext();
                if (i < 0) continue;
                using var request = CancellationTokenSource.CreateLinkedTokenSource(stop);
                _active = request;
                _running = i;
                _nextStart = Environment.TickCount64 + _interval;
                OnlineChapterResult result;
                try
                {
                    result = await _fetch(_book, i, request.Token).WaitAsync(request.Token);
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { continue; }
                catch (Exception) { result = OnlineChapterResult.Failure(ChapterAccess.TemporaryFailure); }
                finally { _active = null; _running = -1; }
                if (request.IsCancellationRequested) continue;
                bool foreground = _wanted == i;
                if (result.Ok)
                {
                    _blocked.Remove(i);
                    Apply(i, result.Paragraphs);
                    if (!foreground) Loaded?.Invoke(i);
                }
                else
                {
                    _blocked[i] = (result, result.IsUnavailable ? long.MaxValue : Environment.TickCount64 + 3500);
                }
                if (foreground)
                {
                    var t = _demand;
                    _demand = null;
                    _wanted = -1;
                    t?.TrySetResult(result);
                    // Give the foreground continuation a chance to move the window first.
                    await Task.Yield();
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task WaitBackgroundSlotAsync(long remaining, CancellationToken stop)
    {
        long until = Environment.TickCount64 + remaining;
        while (_wanted < 0)
        {
            long left = until - Environment.TickCount64;
            if (left <= 0) return;
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
            Task delay = Task.Delay((int)left, wait.Token);
            Task wake = _wake.WaitAsync(wait.Token);
            await Task.WhenAny(delay, wake);
            wait.Cancel();
            try
            {
                await Task.WhenAll(delay, wake);
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                // A demand or window change woke the worker; re-check the target and remaining time.
            }
            if (delay.IsCompletedSuccessfully) return;
        }
    }

    private void Apply(int index, List<Paragraph> paragraphs)
    {
        var chapter = _book.Chapters[index];
        int before = chapter.CountCharacters();
        chapter.Paragraphs = paragraphs;
        chapter.IsLoaded = true;
        chapter.IsUnavailable = false;
        chapter.LoadError = "";
        _book.CharCount += chapter.CountCharacters() - before;
        Track(index);
        Trim(index);
    }

    private void Track(int index)
    {
        if (_resident.TryGetValue(index, out var old)) _bytes -= old.Bytes;
        long bytes = _book.Chapters[index].Paragraphs.Sum(p => 2L * p.Text.Length);
        _resident[index] = (++_stamp, bytes);
        _bytes += bytes;
    }

    private void Trim(int protect)
    {
        while (_resident.Count > MaxChapters || _bytes > MaxBytes)
        {
            int victim = _resident.Keys.Where(i => i != Center && i != protect && i != _wanted)
                .OrderBy(i => Math.Abs(i - Center) <= 3).ThenBy(i => _resident[i].Stamp)
                .DefaultIfEmpty(-1).First();
            if (victim < 0) { _budgetFull = true; break; }
            if (Math.Abs(victim - Center) <= 3) _budgetFull = true;
            var ch = _book.Chapters[victim];
            int before = ch.CountCharacters();
            _bytes -= _resident[victim].Bytes;
            _resident.Remove(victim);
            ch.IsLoaded = false;
            ch.Paragraphs = new();
            _book.CharCount += ch.CountCharacters() - before;
            Evicted?.Invoke(victim);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelDemand();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _blocked.Clear();
        _resident.Clear();
        _bytes = 0;
    }

    public static void ClearLoadedChapters(Book book)
    {
        if (!book.IsOnline) return;
        foreach (var chapter in book.Chapters)
        {
            chapter.IsLoaded = false;
            chapter.Paragraphs = new();
            chapter.LoadError = "";
            chapter.IsUnavailable = false;
        }
        book.Recount();
    }
}
