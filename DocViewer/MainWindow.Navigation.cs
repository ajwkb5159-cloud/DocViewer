using System.Windows;
using System.Windows.Threading;
using DocViewer.Core;
using DocViewer.Core.Online;

namespace DocViewer;

public partial class MainWindow
{
    // _chapter / _page always refer to the last usable layout. A pending load never creates a page.
    private sealed record Target(int Chapter, int Page, int Step = 0, bool Retry = false);
    private enum Turn { Next, Prev, First, Last }
    private readonly Queue<Turn> _turns = new();
    private readonly PageLayoutCache _layouts = new();
    private ChapterLayout? _shown;
    private Target? _target, _failedTarget;
    private CancellationTokenSource? _layoutJob;
    private int _direction = 1;
    private bool _processing, _renderQueued;
    private int _shownChapter = -1;
    private string? _failedCatalog;

    private void Notice(string message = "")
    {
        NoticeText.Text = message;
        ReaderNotice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ResetNavigation()
    {
        CancelTarget();
        _turns.Clear();
        _failedTarget = null;
        _direction = 1;
        _wheelSum = 0;
        _shown = null;
        _shownChapter = -1;
        _layouts.Clear();
        _pages = new();
        Notice();
        _nav?.Close();
        _nav = null;
        // The three user controls are long lived, including the two hidden ones.
        _word.LinesHost.Children.Clear();
        _pdf.LinesHost.Children.Clear();
        _excel.SheetGrid.Children.Clear();
        _excel.FormulaText.Text = "";
        _excel.NameBox.Text = "";
    }

    private void CancelTarget()
    {
        _target = null;
        _layoutJob?.Cancel();
        _layoutJob = null;
        _prefetcher?.CancelDemand();
    }

    private void NextPage() => Move(Turn.Next);
    private void PrevPage() => Move(Turn.Prev);

    private void Move(Turn turn)
    {
        if (!_ready || _closing || _failedCatalog != null || _openingCatalog) return;
        if (_target == null && _shown == null) return;
        if (_target is { Step: not 0 } target && _turns.Count == 0 &&
            ((turn == Turn.Prev && target.Step == 1) || (turn == Turn.Next && target.Step == -1)))
        {
            // Undo a single unresolved boundary crossing without waiting for a network response.
            CancelTarget();
            Notice();
            UpdatePrefetchWindow();
            return;
        }
        _turns.Enqueue(turn);
        DrainTurns();
    }

    private void DrainTurns()
    {
        if (_processing || _target != null || _shown == null) return;
        _processing = true;
        try
        {
            while (_target == null && _turns.TryDequeue(out var op))
            {
                _failedTarget = null;
                Notice();
                if (op is Turn.First or Turn.Last)
                {
                    _page = op == Turn.First ? 0 : _pages.Count - 1;
                    continue;
                }
                _direction = op == Turn.Next ? 1 : -1;
                int page = _page + _direction;
                if ((uint)page < _pages.Count) { _page = page; continue; }
                int next = _chapter + _direction;
                if ((uint)next >= _book.Chapters.Count) continue;
                StartTarget(new Target(next, _direction > 0 ? 0 : int.MaxValue, _direction));
            }
        }
        finally { _processing = false; }
        PresentSoon();
    }

    private void PresentSoon()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _renderQueued = false;
            if (_closing || _shown == null) return;
            Render();
            SaveState();
            if (_target == null) UpdatePrefetchWindow();
        }, DispatcherPriority.Render);
    }

    private void GoChapter(int index)
    {
        if (_closing || _openingCatalog || _failedCatalog != null || (uint)index >= _book.Chapters.Count) return;
        if (_target is { Step: 0, Page: 0 } same && same.Chapter == index)
        {
            _turns.Clear();
            return;
        }
        CancelTarget();
        _turns.Clear();
        _direction = index < _chapter ? -1 : 1;
        StartTarget(new Target(index, 0));
    }

    private void StartTarget(Target target)
    {
        _failedTarget = null;
        var ch = _book.Chapters[target.Chapter];
        var cfg = _skin.CreateConfig(_fontScale, _zoom);
        _layouts.Configure(_skin.Kind, _fontScale, cfg);
        if (!target.Retry && ch.IsLoaded && _layouts.Find(target.Chapter, ch) is { } cached)
        {
            Commit(target, cached);
            return;
        }
        _target = target;
        _layouts.StopWarming();
        if (_shown != null) Notice(PageStatus.LoadingDots);
        else RenderLoading(PageStatus.LoadingDots);
        _ = ResolveAsync(target, cfg);
    }

    private async Task ResolveAsync(Target target, PaginateConfig cfg)
    {
        using var job = new CancellationTokenSource();
        _layoutJob = job;
        var ch = _book.Chapters[target.Chapter];
        try
        {
            if (_book.IsOnline && (!ch.IsLoaded || target.Retry))
            {
                var result = await _prefetcher!.RequireAsync(target.Chapter, target.Retry);
                if (job.IsCancellationRequested || !ReferenceEquals(target, _target)) return;
                if (!result.Ok)
                {
                    FailTarget(target, result.Error, result.IsUnavailable);
                    return;
                }
            }
            var pages = await Paginator.PaginateAsync(ch.Paragraphs, cfg, job.Token);
            if (job.IsCancellationRequested || !ReferenceEquals(target, _target)) return;
            var layout = new ChapterLayout(pages);
            _layouts.Put(target.Chapter, ch, layout);
            Commit(target, layout);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception)
        {
            if (ReferenceEquals(target, _target)) FailTarget(target, "本章暂时无法加载，按 Ctrl+R 重试", false);
        }
        finally { if (ReferenceEquals(job, _layoutJob)) _layoutJob = null; }
    }

    private void Commit(Target target, ChapterLayout layout)
    {
        _target = null;
        _failedTarget = null;
        _chapter = target.Chapter;
        _shownChapter = _chapter;
        _shown = layout;
        _pages = layout.Pages;
        _page = Math.Clamp(target.Page, 0, _pages.Count - 1);
        _layouts.Center(_chapter);
        Notice();
        if (!_processing) DrainTurns();
    }

    private void FailTarget(Target target, string reason, bool unavailable)
    {
        _target = null;
        _failedTarget = target;
        var ch = _book.Chapters[target.Chapter];
        ch.LoadError = reason;
        ch.IsUnavailable = unavailable;
        if (_shown == null)
        {
            _turns.Clear();
            RenderLoading(reason, isError:true);
            return;
        }
        // At a blocked edge discard forward repeats only. A queued reversal is still meaningful.
        if (target.Step == 0) _turns.Clear();
        else while (_turns.TryPeek(out var op) && op == (target.Step == 1 ? Turn.Next : Turn.Prev)) _turns.Dequeue();
        Notice($"第 {target.Chapter + 1} 章 · {reason}");
        if (_turns.Count > 0) DrainTurns();
    }

    private void RetryCurrentChapter()
    {
        if (_openingCatalog || _closing) return;
        if (_failedCatalog != null) { _ = OpenOnlineSpecAsync(_failedCatalog); return; }
        if (!_book.IsOnline || _target != null) return;
        var target = _failedTarget ?? new Target(_chapter, _page);
        _turns.Clear();
        StartTarget(target with { Retry = true });
    }

    private void Repaginate(bool render)
    {
        if (!_ready || _openingCatalog || _closing || _failedCatalog != null) return;
        var cfg = _skin.CreateConfig(_fontScale, _zoom);
        bool changed = _layouts.Configure(_skin.Kind, _fontScale, cfg);
        var pending = _target;
        if (changed && pending != null)
        {
            // Preserve the shared fetch while replacing a stale layout continuation.
            _layoutJob?.Cancel();
            _target = null;
        }
        var chapter = _book.Chapters[_chapter];
        if (chapter.IsLoaded)
        {
            var anchor = _shownChapter == _chapter ? _shown?.Offset(_page) : null;
            var layout = _layouts.Find(_chapter, chapter);
            if (layout == null)
            {
                layout = new ChapterLayout(Paginator.Paginate(chapter.Paragraphs, cfg));
                _layouts.Put(_chapter, chapter, layout);
            }
            _layouts.Center(_chapter);
            _shown = layout;
            _shownChapter = _chapter;
            _pages = layout.Pages;
            _page = anchor.HasValue && changed ? layout.FindPage(anchor.Value) : Math.Clamp(_page,0,_pages.Count-1);
            if (render) Render();
            if (_book.IsOnline && pending == null) UpdatePrefetchWindow();
        }
        else if (_failedTarget != null)
            RenderLoading(chapter.LoadError, true);
        else if (pending == null)
            StartTarget(new Target(_chapter, _page));
        if (changed && pending != null) StartTarget(pending with { });
        else if (_shown != null && changed) SaveState();
    }

    private void UpdatePrefetchWindow()
    {
        if (_prefetcher == null || _shown == null || _target != null || _closing) return;
        _prefetcher.UpdateWindow(_chapter, _direction);
        WarmNeighbors();
    }

    private async void WarmNeighbors()
    {
        if (_closing || _target != null || _shown == null || !_book.IsOnline) return;
        try { await _layouts.WarmAsync(_book, _direction, _skin.CreateConfig(_fontScale, _zoom)); }
        catch (Exception ex)
        {
            // A speculative layout must not prevent an on-demand retry.
            System.Diagnostics.Debug.WriteLine($"Layout prefetch: {ex.GetType().Name}");
        }
    }
}
