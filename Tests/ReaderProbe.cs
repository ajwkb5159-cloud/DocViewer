using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DocViewer.Core;
using DocViewer.Core.Online;
using DocViewer.Skins;

namespace DocViewer;

// Linked only into a throwaway test build. No user data, startup auto-resume or test hooks in retail.
internal sealed class Fixture : IOnlineSource
{
    public SourceDefinition Definition { get; } = new() { Id = "fixture", Name = "Test", RequestIntervalMs = 200 };
    public string Id => Definition.Id;
    public string Name => Definition.Name;
    public int Requests;
    public int Delay = 85;
    public int Trial = -1, Timeout = -1;
    public long Arrived;
    public int IgnoreCancellation = -1;
    public static List<Paragraph> Body(int c) => Enumerable.Range(0, 85)
        .Select(i => new Paragraph { Text = i==0 ? $"[{c:000}-000] 测试章节，长夜将尽，远处的信号灯亮起。" : $"[{c:000}-{i:000}] 测试正文，云过山岗，远处的信号灯亮起。", IsHeading = i == 0 }).ToList();

    public Book Book(string id = "1", bool warm = false)
    {
        var b = new Book { Name = "Fixture", RemoteId = id, SourceId = Id };
        for (int c = 0; c < 90; c++)
        {
            var cached = warm && c >= 8 && c <= 12;
            b.Chapters.Add(new Chapter { Title = Body(c)[0].Text, RemoteId = c.ToString(), WordCount = 2250,
                IsLoaded = cached, Paragraphs = cached ? Body(c) : new() });
        }
        b.Recount();
        return b;
    }

    public async Task<string> GetChapterTextAsync(string book, OnlineChapterInfo chapter,CancellationToken token)
    {
        int c = int.Parse(chapter.Id);
        Interlocked.Increment(ref Requests);
        await Task.Delay(c == IgnoreCancellation ? 370 : Delay, c == IgnoreCancellation ? CancellationToken.None : token);
        if (c == Timeout) throw new TimeoutException("timeout");
        if (c == Trial) return "一段试读数据\n本章未完，请点击下一页";
        var text = string.Join("\n", Body(c).Skip(1).Select(p=>p.Text));
        if (c == 45) Interlocked.Exchange(ref Arrived, Stopwatch.GetTimestamp());
        return text;
    }

    public Task<IReadOnlyList<OnlineBookInfo>> SearchAsync(string key,int page,CancellationToken ct)=>throw new NotSupportedException();
    public Task<OnlineBookInfo?> GetBookInfoAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
    public Task<IReadOnlyList<OnlineChapterInfo>> GetCatalogAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
}

public partial class MainWindow
{
    private readonly List<string> failures = new();
    private readonly List<object> metrics = new();
    private readonly Fixture fixture = new();
    private readonly List<string> checks = new();
    private static double Ms(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    private void Check(bool ok,string title)
    {
        if (!ok) { failures.Add(title); Console.WriteLine("FAIL " + title); }
        else checks.Add(title);
    }
    private void Register()
    {
        var field = typeof(OnlineLibrary).GetField("_sources", BindingFlags.NonPublic|BindingFlags.Instance)!;
        var map=(IDictionary<string,IOnlineSource>)field.GetValue(OnlineLibrary.Instance)!;
        map[fixture.Id]=fixture;
    }

    private static async Task Frame()
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Tick(object? s,EventArgs e) => t.TrySetResult();
        CompositionTarget.Rendering += Tick;
        try { await t.Task.WaitAsync(TimeSpan.FromSeconds(4)); }
        finally { CompositionTarget.Rendering -= Tick; }
    }

    private static IEnumerable<TextBlock> TextNodes(DependencyObject host)
    {
        if (host is TextBlock block) yield return block;
        else for (int i=0; i<VisualTreeHelper.GetChildrenCount(host);i++)
            foreach(var text in TextNodes(VisualTreeHelper.GetChild(host,i))) yield return text;
    }

    private bool VisibleAt(int chapter,int page, List<List<PageLine>> reference)
    {
        if (_chapter!=chapter || _page!=page || !_book.Chapters[chapter].IsLoaded || !SkinHostValid()) return false;
        var expected=reference[page].Select(l=>l.Text.Trim().Replace("[010-",$"[{chapter:000}-")).ToArray();
        IEnumerable<TextBlock> items = _skin.Kind == SkinKind.Excel
            ? _excel.SheetGrid.Children.OfType<Border>().Where(x=>Grid.GetColumn(x)==2 && Grid.GetRow(x)>=2)
                .Select(x=>x.Child).OfType<TextBlock>()
            : TextNodes(_skin.Kind==SkinKind.Word ? _word.LinesHost : _pdf.LinesHost);
        var actual=items.Where(x=>x.IsVisible && x.ActualHeight>0 && x.Text.Trim().Length>0).Select(x=>x.Text.Trim());
        return actual.SequenceEqual(expected);
    }
    private bool SkinHostValid()=>SkinHost.IsArrangeValid && SkinHost.IsMeasureValid;

    private async Task<bool> WaitVisible(int chapter,int page,List<List<PageLine>> reference,int timeout=1200)
    {
        long start=Stopwatch.GetTimestamp();
        do { await Frame(); if (VisibleAt(chapter,page,reference)) return true; } while (Ms(start)<timeout);
        return false;
    }

    private void Stats(string name,List<double> times)
    {
        times.Sort();
        if(times.Count==0) Check(false,name+" no successful samples");
        double At(double p)=> times.Count==0 ? -1 : Math.Round(times[(int)Math.Ceiling(times.Count*p)-1],2);
#if READER_V2
        if(name=="warm" || name=="cross") Check(At(.95)<=50,_skin.Kind+" "+name+" <=50ms");
        if(name=="body") Check(At(.95)<=150,_skin.Kind+" layout <=150ms");
        if(name=="feedback") Check(At(1)<=100,_skin.Kind+" feedback <=100ms");
#endif
        metrics.Add(new { Skin=_skin.Kind.ToString(), Case=name, N=times.Count, Median=At(.5),P95=At(.95),Max=At(1) });
        Console.WriteLine($"{_skin.Kind} {name} n={times.Count} P95={At(.95)}");
    }

    private async Task Profile(SkinKind skin,int groups)
    {
        int requests = fixture.Requests;
        SwitchSkin(skin);
        AdoptOnlineBook(fixture.Book("profile"+skin,true), false, 10,0);
        await Task.Delay(450);
        var reference=Paginator.Paginate(Fixture.Body(10),_skin.CreateConfig(_fontScale,_zoom));
        int count=reference.Count;
        Check(count>=2 && await WaitVisible(10,0,reference),$"{skin} fixture setup");
        if(failures.Count>0 && !VisibleAt(10,0,reference)) throw new Exception($"Layout {skin} {count}/{_pages.Count} {_chapter}:{_page}");
        var same = new List<double>(); var cross = new List<double>(); var body = new List<double>();
        for(int i=0;i<40;i++)
        {
            long tick=Stopwatch.GetTimestamp();
            if(i%2==0) NextPage(); else PrevPage();
            if(await WaitVisible(10,1-i%2,reference)) same.Add(Ms(tick)); else Check(false,skin+" in chapter "+i);
        }
        for(int i=0;i<40;i++)
        {
            long tick=Stopwatch.GetTimestamp();
            if(i%2==0) PrevPage(); else NextPage();
            if(await WaitVisible(9+i%2,i%2==0?count-1:0,reference)) cross.Add(Ms(tick)); else Check(false,skin+" cross "+i);
        }
        for(int i=0;i<24;i++)
        {
            int c=i%2==0 ? 12:8;
            long tick=Stopwatch.GetTimestamp();
            GoChapter(c);
            if(await WaitVisible(c,0,reference)) body.Add(Ms(tick)); else Check(false,skin+" layout "+i);
        }
        Stats("warm",same); Stats("cross",cross); Stats("body",body);
        GoChapter(10); await WaitVisible(10,0,reference);
        // Starts on the final page of a chapter with a genuinely cold next chapter.
        var edge = fixture.Book("edge"+skin);
        edge.Chapters[10].IsLoaded=true;
        edge.Chapters[10].Paragraphs=Fixture.Body(10);
        AdoptOnlineBook(edge,false,10,count-1);
        NextPage(); PrevPage(); PrevPage();
        await Task.Delay(440);
        Check(await WaitVisible(10,count-2,reference,220),skin+" pending reverse");
        var cold=new List<double>(); var response=new List<double>(); var feedback=new List<double>();
        for(int i=0;i<6;i++)
        {
            var book=fixture.Book($"cold{skin}{i}");
            fixture.Arrived=0;
            long tick=Stopwatch.GetTimestamp();
            AdoptOnlineBook(book,false,45);
            await Frame();
            feedback.Add(Ms(tick));
            if(await WaitVisible(45,0,reference) && fixture.Arrived!=0) {
                cold.Add(Ms(tick)); response.Add(Ms(fixture.Arrived));
            } else Check(false,skin+" cold "+i);
        }
        Stats("feedback",feedback);Stats("network",cold);Stats("afterResponse",response);
        var burst=new List<double>();
        var random = new Random(2048);
        int dispatched = 0;
        int n=0, bad=0, peak=0;
        for(int g=0;g<groups;g++)
        {
            var next=fixture.Book($"stress{skin}{g}");
            next.Chapters[10].IsLoaded=true; next.Chapters[10].Paragraphs=Fixture.Body(10);
            AdoptOnlineBook(next,false,10,count-1);
            await WaitVisible(10,count-1,reference);
            int pos=11*count-1;
            long last=0;
            var script=Enumerable.Range(0,10).Select(i=> (g%5) switch {
                0=>1,1=> -1,2=> i%2==0 ? 1:-1,3=>random.Next(2)*2-1,
                _=> i%3==0 ? random.Next(2,75):1
            }).ToArray();
            long start=Stopwatch.GetTimestamp();
            await Task.Run(async ()=>{
                for(int i=0;i<script.Length;i++)
                {
                    double wait=50*i-Ms(start);
                    if(wait>0) await Task.Delay(TimeSpan.FromMilliseconds(wait));
                    int op=script[i];
                    pos=op>1 ? op*count : Math.Clamp(pos+op,0,90*count-1);
                    last=Stopwatch.GetTimestamp();
                    _ = Dispatcher.InvokeAsync(()=>{ dispatched++; if(op==1)NextPage();else if(op==-1)PrevPage();else GoChapter(op); },
                        DispatcherPriority.Input);
                }
            });
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);
            n+=script.Length;
            if (await WaitVisible(pos/count,pos%count,reference,650)) burst.Add(Ms(last));
            else {bad++;Console.WriteLine($"{skin} g={g} expected={pos/count}:{pos%count} got={_chapter}:{_page}");}
#if READER_V2
            _writer.Flush();
            var saved=AppState.Load();
            var history=HistoryStore.Find(HistoryStore.OnlineKey(_book.SourceId,_book.RemoteId));
            if(saved.Chapter!=_chapter || saved.Page!=_page || saved.OnlineBookId!=_book.RemoteId ||
              history?.Page!=_page || history.Chapter!=_chapter)
                Check(false,$"{skin} saved position group {g}");
#endif
            peak=Math.Max(peak,_book.Chapters.Count(ch=>ch.IsLoaded));
        }
        Stats("burst",burst);
        Check(n==dispatched,skin+" dispatched "+dispatched);
        Check(bad==0,skin+" failed groups "+bad+"/"+groups);
        metrics.Add(new { Skin=skin.ToString(),Inputs=n,WrongGroups=bad,PeakLoaded=peak,Requests=fixture.Requests-requests });
    }

    // Sequential playback includes prefetch time. The position oracle uses the known uniform layout.
    private async Task StreamProfile()
    {
        foreach(var skin in new[]{ SkinKind.Word,SkinKind.Excel,SkinKind.Pdf })
        {
            SwitchSkin(skin);
            int before=fixture.Requests;
            var book=fixture.Book("stream"+skin,true);
            AdoptOnlineBook(book,false,10,0);
            await Task.Delay(400);
            var reference=Paginator.Paginate(Fixture.Body(10),_skin.CreateConfig(_fontScale,_zoom));
            int peak=0, hits=0, wrong=0, boundaries=0;
            long bodyBytes=0;
            var times=new List<double>();
            var edges=new List<double>();
            int count=reference.Count;
            for(int input=1;input<=count*35;input++)
            {
                int chapter=10+input/count;
                int page=input%count;
                bool boundary=page==0;
                if(boundary)
                {
                    boundaries++;
                    if(book.Chapters[chapter].IsLoaded) hits++;
                }
                long start=Stopwatch.GetTimestamp();
                NextPage();
                if(await WaitVisible(chapter,page,reference))
                {
                    double latency=Ms(start);
                    times.Add(latency);
                    if(boundary) edges.Add(latency);
                }
                else wrong++;
                peak=Math.Max(peak,book.Chapters.Count(c=>c.IsLoaded));
                bodyBytes=Math.Max(bodyBytes,book.Chapters.Where(c=>c.IsLoaded)
                    .Sum(c=>c.Paragraphs.Sum(p=>2L*p.Text.Length)));
                var delay=125-Ms(start);
                if(delay>0) await Task.Delay(TimeSpan.FromMilliseconds(delay));
            }
            Check(wrong==0,skin+" stream correctness");
            Stats("stream",times);
            Stats("streamCross",edges);
            metrics.Add(new { Skin=skin.ToString(),Inputs=count*35,Wrong=wrong,Boundaries=boundaries,CacheHits=hits,
                PeakLoaded=peak,PeakBodyBytes=bodyBytes,Requests=fixture.Requests-before,
                ProcessPeakBytes=Process.GetCurrentProcess().PeakWorkingSet64 });
        }
    }

    public async Task ProbeAsync(string mode)
    {
        Console.WriteLine("Start "+mode);
        try
        {
#if READER_V2
            if(mode=="public") { await CheckPublic(); return; }
#endif
            SourceStore.Update(fixture.Definition);
            Register();
            await Task.Delay(220);
            if(mode.EndsWith("stream")) { await StreamProfile(); return; }
#if READER_V2
            if(mode=="regression"){ await VerifyReader();return; }
#endif
            foreach(var skin in new[]{ SkinKind.Word,SkinKind.Excel,SkinKind.Pdf })
                await Profile(skin,mode=="smoke"?5:100);
#if READER_V2
            await VerifyReader();
#endif
        }
        finally
        {
            var result=new { Mode=mode,Run=Path.GetFileName(Path.GetDirectoryName(AppPaths.Root)),
                Scenarios=checks, Time=DateTimeOffset.Now, Framework=Environment.Version.ToString(),Processors=Environment.ProcessorCount,
                Window=new[]{ActualWidth,ActualHeight}, Metrics=metrics, Failures=failures, Checks=checks.Count };
            File.WriteAllText(Path.Combine(AppPaths.Root,"report.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
