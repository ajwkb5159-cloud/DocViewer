#if READER_V2
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DocViewer.Core;
using DocViewer.Core.Online;
using DocViewer.Skins;

namespace DocViewer;

internal sealed class TestAccount : IReaderAccount
{
    public string SourceId => "fixture";
    public LoginState State { get; private set; } = LoginState.SignedOut;
    public bool SupportsFullText => true;
    public bool Entitled;
    public int Reads;
    public event Action? Changed;
    public Task LoginAsync(CancellationToken ct) { State=LoginState.SignedIn; Changed?.Invoke(); return Task.CompletedTask; }
    public Task LogoutAsync(CancellationToken ct) { State=LoginState.SignedOut; Changed?.Invoke(); return Task.CompletedTask; }
    public Task<ChapterAccess> CheckAccessAsync(string id,OnlineChapterInfo ch,CancellationToken ct)
        =>Task.FromResult(Entitled?ChapterAccess.Complete:ChapterAccess.Denied);
    public Task<string> ReadEntitledChapterAsync(string id,OnlineChapterInfo ch,CancellationToken ct)
    {
        Reads++;
        return Task.FromResult(string.Join("\n", Fixture.Body(int.Parse(ch.Id)).Skip(1).Select(p=>p.Text)));
    }
}

public partial class MainWindow
{
    // This is a separate, explicit smoke check. No stress loop, account, sidecar or paid content.
    private async Task CheckPublic()
    {
        foreach(var (id,query) in new[]{("qimao","剑来"),("fanqie","十日终焉"),("zongheng","剑来")})
        {
            string stage="search";
            try
            {
                var def=SourceStore.Find(id)!.Clone();
                def.UseSidecar=false;
                SourceStore.Update(def);
                var source=OnlineLibrary.Instance.GetSource(id)!;
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var books=await source.SearchAsync(query,1,stop.Token);
                var first=books.First();
                stage="catalog";
                await Task.Delay(def.RequestIntervalMs,stop.Token);
                var catalog=await source.GetCatalogAsync(first.BookId,stop.Token);
                stage="free chapter";
                var chapter=catalog.First(x=>!x.IsVip);
                await Task.Delay(def.RequestIntervalMs,stop.Token);
                long t=Stopwatch.GetTimestamp();
                var body=await OnlineLibrary.Instance.ReadCheckedAsync(source,first.BookId,chapter,stop.Token);
                var paragraphs=ContentParser.ToParagraphs(body,false);
                if(paragraphs.Count==0) throw new InvalidOperationException();
                metrics.Add(new {Source=id, Stage=stage, Result="ok", Books=books.Count, Chapters=catalog.Count,
                    Characters=body.Length, RequestMs=Math.Round(Ms(t),2)});
                var flagged=catalog.FirstOrDefault(x=>x.IsVip);
                if(flagged!=null)
                {
                    stage="flagged chapter";
                    await Task.Delay(def.RequestIntervalMs,stop.Token);
                    try
                    {
                        string text=await OnlineLibrary.Instance.ReadCheckedAsync(source,first.BookId,flagged,stop.Token);
                        metrics.Add(new {Source=id, Stage=stage, Result="complete", Characters=text.Length});
                    }
                    catch(ChapterAccessException denied) when (denied.Status!=ChapterAccess.PendingIntegration || id=="qimao")
                    {
                        metrics.Add(new {Source=id, Stage=stage, Result=denied.Status.ToString()});
                    }
                }
            }
            catch(Exception e)
            {
                metrics.Add(new { Source=id, Stage=stage, Result=e is ChapterAccessException denied?
                    denied.Status.ToString():e.GetType().Name, Reason=e.GetBaseException().GetType().Name });
                Check(false,id+" "+stage);
            }
        }
    }

    private async Task CheckCompatibility()
    {
        var errors = new List<string>();
        await OnlineTestRunner.TestCustomAsync(_ => { }, errors.Add);
        Check(errors.Count == 0, "custom source " + string.Join(" ",errors));
        errors.Clear();
        await OnlineTestRunner.TestPrefetchAsync(_ => { }, errors.Add);
        Check(errors.Count == 0,"prefetch priority, cancellation and dispose " + string.Join(" ", errors));

        var txt = Path.Combine(AppPaths.Root, "local.txt");
        await File.WriteAllTextAsync(txt, string.Join("\n", Enumerable.Range(1,8).Select(i =>
            $"第{i}章 测试\n"+string.Concat(Enumerable.Repeat("验证中文标点和英文 Word 2026 的混排与完整性。", 88)))));
        OpenLocalHistory(txt, 3, 1);
        await Frame();
        Check(_chapter == 3 && _page == 1 && _pages.Count>1, "TXT history restore");
        SwitchSkin(SkinKind.Excel);
        await Frame();
        SetZoom(1.6,true);
        await Frame();
        CheckExcelLayout(new());
        Check(_pages[0].Any(line=>!line.IsHeading && line.Text.Contains("验证中文")), "Excel long paragraph starts on first page");
        SwitchSkin(SkinKind.Word);
        await Frame();
        _writer.Flush();
        var saved=AppState.Load();
        Check(saved.Skin=="word" && saved.Chapter==_chapter && saved.Page==_page,"layout before saving");
        var epub=Path.Combine(AppPaths.Root, "local.epub");
        using(var archive=System.IO.Compression.ZipFile.Open(epub,System.IO.Compression.ZipArchiveMode.Create))
        {
            void Add(string path,string text)
            {
                using var sw=new StreamWriter(archive.CreateEntry(path).Open());
                sw.Write(text);
            }
            Add("META-INF/container.xml","<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
            Add("book.opf","<package><manifest><item id='a' href='a.xhtml'/><item id='b' href='b.xhtml'/></manifest>"+
                "<spine><itemref idref='a'/><itemref idref='b'/></spine></package>");
            Add("a.xhtml","<html><body><h1>第一章</h1><p>日出。</p></body></html>");
            Add("b.xhtml","<html><body><h1>第二章</h1><p>月落。</p></body></html>");
        }
        LoadBook(epub);
        NextPage();
        await Task.Delay(100);
        Check(_chapter == 1 && _pages[_page].Any(l => l.Text.Contains("月落")), "EPUB chapter switch");
        _writer.Flush();
        Check(AppState.Load().BookPath == epub,"new book persisted");
    }

    private async Task VerifyReader()
    {
        bool Rejected(string body)
        {
            try { ChapterChecks.Verify(body,0);return false; }
            catch(ChapterAccessException) { return true; }
        }
        Check(!Rejected("短章，全文。") && Rejected("上半章\n本章未完，请点击下一页") &&
              Rejected("前两段\n试读结束") && Rejected(""),"source integrity");
        try
        {
            _ = ZonghengSource.ParseChapterHtml("<div class=\"content\" data-prescription=\"1\">试看</div>");
            Check(false,"preview markup");
        }
        catch(ChapterAccessException ex){ Check(ex.Status==ChapterAccess.Trial,"preview markup"); }
        var editor=new SourceEditorWindow {ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-6000, Top=0};
        editor.Show();
        await Frame();
        for(int i=0;i<3;i++)
        {
            editor.SourceList.SelectedIndex=i;
            await Frame();
            Check(!editor.LoginButton.IsEnabled && editor.LoginLabel.Text.Contains("待接入")
                && editor.FullTextLabel.Text.Contains("待接入"),"pending account "+i);
        }
        var img=new RenderTargetBitmap((int)editor.ActualWidth,(int)editor.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        img.Render(editor);
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(img));
        using(var stream=File.Create(Path.Combine(AppPaths.Root,"account-panel.png"))) png.Save(stream);
        editor.Close();

        SwitchSkin(SkinKind.Word);
        await Frame();
        var reference=Paginator.Paginate(Fixture.Body(10),_skin.CreateConfig(_fontScale,_zoom));
        var last=reference.Count-1;
        var book=fixture.Book("barrier");
        book.Chapters[10].IsLoaded=true;
        book.Chapters[10].Paragraphs=Fixture.Body(10);
        fixture.Trial=11;
        AdoptOnlineBook(book,false,10,last);
        for(int i=0;i<20;i++) NextPage();
        await Task.Delay(480);
        _writer.Flush();
        var state=AppState.Load();
        Check(_failedTarget?.Chapter==11 && await WaitVisible(10,last,reference) && !book.Chapters[11].IsLoaded &&
            !book.Chapters[12].IsLoaded && state.Chapter==10 && state.Page==last,"trial boundary");
        PrevPage();
        Check(await WaitVisible(10,last-1,reference),"reverse after trial");
        fixture.Trial=-1;
        fixture.Timeout=60;
        GoChapter(60);
        await Task.Delay(500);
        Check(_failedTarget?.Chapter==60 && _chapter==10,"timeout preserves text");
        fixture.Timeout=-1;
        RetryCurrentChapter();
        Check(await WaitVisible(60,0,reference),"retry failed target");
        fixture.IgnoreCancellation=49;
        GoChapter(49);
        await Task.Delay(230);
        GoChapter(57);
        await Task.Delay(500);
        Check(await WaitVisible(57,0,reference) && !book.Chapters[49].IsLoaded,"late response cannot overwrite");
        fixture.IgnoreCancellation=-1;
        GoChapter(89);
        Move(Turn.Last); NextPage(); PrevPage();
        Check(await WaitVisible(89,last-1,reference),"ordered book boundary");
        GoChapter(0); PrevPage(); NextPage();
        Check(await WaitVisible(0,1,reference),"ordered start boundary");
        GoChapter(66); SwitchSkin(SkinKind.Excel);
        await Task.Delay(520);
        SetZoom(1.5,true);
        await Frame();
        Check(_chapter==66 && _shown!=null,"layout during fetch");
        CheckExcelLayout(new());
        Check(true,"Excel complete and no overflow");
        SwitchSkin(SkinKind.Pdf);
        await Frame();
        var hinted = await OnlineLibrary.Instance.ReadCheckedAsync(fixture, "1",
            new OnlineChapterInfo { Id = "10", Title = "hint", Index = 11, WordCount = 2250, IsVip = true },
            CancellationToken.None);
        Check(hinted.Length > 0, "catalog VIP hint delegates to source without account");
        var hintBook = fixture.Book("vip-hint");
        hintBook.Chapters[5].IsVip = true;
        using (var hintWorker = new ChapterPrefetcher(hintBook,
            (b, i, ct) => Task.FromResult(OnlineChapterResult.Success(Fixture.Body(i))), 0))
        {
            hintWorker.UpdateWindow(4);
            int start = Environment.TickCount;
            while (!hintBook.Chapters[5].IsLoaded && Environment.TickCount - start < 2000)
                await Task.Delay(20);
            Check(hintBook.Chapters[5].IsLoaded, "catalog VIP hint does not block complete prefetch");
        }
        var account=new TestAccount();
        OnlineLibrary.Instance.Accounts.Register(account);
        var restricted=fixture.Book("access");
        restricted.Chapters[10].IsVip=true;
        AdoptOnlineBook(restricted,false,10);
        await Task.Delay(100);
        Check(_shown==null && _failedTarget!=null && account.Reads==0,"not signed in");
        await account.LoginAsync(CancellationToken.None);
        await Task.Delay(100);
        Check(_shown==null && _failedTarget!=null && account.Reads==0,"not entitled");
        account.Entitled=true;
        RetryCurrentChapter();
        await Task.Delay(500);
        Check(_shown!=null && _chapter==10 && account.Reads==1,"entitled full text");
        await account.LogoutAsync(CancellationToken.None);
        await Task.Delay(150);
        Check(!restricted.Chapters[10].IsLoaded && _shown==null && _layouts.Count==0 &&
            _word.LinesHost.Children.Count==0 && _excel.SheetGrid.Children.Count==0 &&
            !TextNodes(_pdf.LinesHost).Any(x=>x.Text.Contains("[010-")),"logout clears three skins");
        Check(book.Chapters.All(c=>!c.IsLoaded && c.Paragraphs.Count==0),"clear previous book");
        Check(!Directory.GetFiles(AppPaths.Root,"*.json").Any(p=>File.ReadAllText(p).Contains("云过山岗")),"no disk body cache");

        var longBook=fixture.Book("long");
        using var worker=new ChapterPrefetcher(longBook,(b,i,ct)=>Task.FromResult(OnlineChapterResult.Success(Fixture.Body(i))),0);
        int peak=0;
        for(int i=0;i<80;i++)
        {
            var r=await worker.RequireAsync(i);
            worker.UpdateWindow(i);
            peak=Math.Max(peak,longBook.Chapters.Count(c=>c.IsLoaded));
            if(!r.Ok || !longBook.Chapters[i].IsLoaded) {Check(false,"long book missing "+i);break;}
        }
        Check(peak<=12 && !longBook.Chapters[0].IsLoaded && worker.ResidentBytes<=16*1024*1024,"bounded cache "+peak);
        metrics.Add(new {Scenario="longBook",PeakLoaded=peak,Bytes=worker.ResidentBytes});
        await Task.Delay(50);
        await CheckCompatibility();
    }
}
#endif
