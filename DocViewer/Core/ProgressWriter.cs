using System.Windows.Threading;

namespace DocViewer.Core;

internal sealed class ProgressWriter
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private long _first;
    private AppState? _pending;
    private HistoryEntry? _history;
    private Task _lastWrite = Task.CompletedTask;

    public ProgressWriter() => _timer.Tick += (_, _) => Commit();

    public void Schedule(AppState state, HistoryEntry? entry)
    {
        _timer.Stop();
        long now = Environment.TickCount64;
        if (_pending == null) _first = now;
        _pending = state.Snapshot();
        _history = entry ?? _history;
        int delay = (int)Math.Clamp(_first + 2000 - now, 0, 300);
        if (delay == 0) { Commit(); return; }
        _timer.Interval = TimeSpan.FromMilliseconds(delay);
        _timer.Start();
    }

    private void Commit()
    {
        _timer.Stop();
        if (_pending == null) return;
        var state = _pending;
        var entry = _history;
        _pending = null;
        _history = null;
        _lastWrite = _lastWrite.ContinueWith(_ =>
        {
            state.Save();
            if (entry != null) HistoryStore.Touch(entry);
        }, TaskScheduler.Default);
    }

    public void Flush()
    {
        Commit();
        _lastWrite.GetAwaiter().GetResult();
    }
}
