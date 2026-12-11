using System.IO;
using System.Net;
using System.Text;

namespace DocViewer.Core.Online;

/// <summary>联网自测：七猫、番茄、sidecar、自定义书源。结果写入报告，不影响正常使用。</summary>
public static class OnlineTestRunner
{
    public static async Task RunAsync(string reportPath)
    {
        var log = new List<string>();
        int failures = 0;

        void Line(string text) => log.Add(text);
        void Fail(string text)
        {
            failures++;
            log.Add("FAILED: " + text);
        }

        Line("== 七猫 ==");
        try
        {
            await TestQimaoAsync(Line, Fail);
        }
        catch (Exception ex)
        {
            Fail("七猫异常：" + ex);
        }

        Line("");
        Line("== 番茄 ==");
        try
        {
            await TestFanqieAsync(Line, Fail);
        }
        catch (Exception ex)
        {
            Fail("番茄异常：" + ex);
        }

        Line("");
        Line("== 纵横 ==");
        try
        {
            await TestZonghengAsync(Line, Fail);
        }
        catch (Exception ex)
        {
            Fail("纵横异常：" + ex);
        }

        Line("");
        Line("== 书库/榜单 ==");
        try
        {
            await TestDiscoverAsync(Line, Fail);
        }
        catch (Exception ex)
        {
            Fail("书库/榜单异常：" + ex);
        }

        Line("");
        Line("== 阅读历史 ==");
        try
        {
            TestHistoryStore(Line, Fail);
        }
        catch (Exception ex)
        {
            Fail("阅读历史异常：" + ex);
        }

        Line("");
        Line("== 自定义书源 ==");
        try
        {
            await TestCustomAsync(Line, Fail);
        }
        catch (Exception ex)
        {
            Fail("自定义书源异常：" + ex);
        }

        Line("");
        Line("== 书源持久化 ==");
        try
        {
            TestSourceStore(Line, Fail);
        }
        catch (Exception ex)
        {
            Fail("书源持久化异常：" + ex);
        }

        Line("");
        log.Add(failures == 0 ? "ONLINETEST OK" : $"ONLINETEST FAILED ({failures})");

        try
        {
            string? dir = Path.GetDirectoryName(reportPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllLines(reportPath, log, new UTF8Encoding(false));
        }
        catch
        {
            // 报告写不进去也不影响程序退出
        }
    }

    private static async Task TestQimaoAsync(Action<string> line, Action<string> fail)
    {
        var def = SourceDefinition.Builtin("qimao", "七猫小说", 1200);
        var source = new QimaoSource(def);

        OnlineBookInfo? book = null;
        foreach (string keyword in new[] { "斗罗大陆", "剑来", "绝世唐门" })
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var results = await source.SearchAsync(keyword, 1, cts.Token);
            line($"搜索「{keyword}」-> {results.Count} 本");
            if (results.Count > 0)
            {
                book = results[0];
                line($"  选中：{book.Name} / {book.Author} / id={book.BookId} / {book.WordCount} 字");
                break;
            }
        }

        if (book == null)
        {
            fail("七猫搜索没有结果");
            return;
        }

        using var catalogCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var chapters = await source.GetCatalogAsync(book.BookId, catalogCts.Token);
        line($"目录：{chapters.Count} 章，第一章「{chapters[0].Title}」");
        if (chapters.Count == 0)
        {
            fail("七猫目录为空");
            return;
        }

        foreach (int index in new[] { 0, Math.Min(19, chapters.Count - 1) })
        {
            using var contentCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            string text = await source.GetChapterTextAsync(book.BookId, chapters[index], contentCts.Token);
            int cjk = CountCjk(text);
            int pua = CountPua(text);
            line($"正文 #{index + 1}：{text.Length} 字，中文 {cjk}，PUA {pua}");
            line("  开头：" + Preview(text));
            if (text.Length < 50 || cjk < 30) fail($"七猫第 {index + 1} 章正文异常");
            if (pua > 0) fail($"七猫第 {index + 1} 章正文含 PUA 字符");
        }
    }

    private static async Task TestFanqieAsync(Action<string> line, Action<string> fail)
    {
        var def = SourceDefinition.Builtin("fanqie", "番茄小说", 1500, useSidecar: true);
        var source = new FanqieSource(def);

        OnlineBookInfo? book = null;
        foreach (string keyword in new[] { "十日终焉", "诡秘之主", "开局" })
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var results = await source.SearchAsync(keyword, 1, cts.Token);
            line($"搜索「{keyword}」-> {results.Count} 本");
            if (results.Count > 0)
            {
                book = results[0];
                line($"  选中：{book.Name} / {book.Author} / id={book.BookId}");
                break;
            }
        }

        if (book == null)
        {
            fail("番茄搜索没有结果");
            return;
        }

        using var catalogCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var chapters = await source.GetCatalogAsync(book.BookId, catalogCts.Token);
        line($"目录：{chapters.Count} 章，第一章「{chapters[0].Title}」");
        if (chapters.Count < 2)
        {
            fail("番茄目录过少");
            return;
        }

        line($"sidecar：{(SidecarClient.Instance.IsAvailable ? "已安装" : "未安装")}");
        if (SidecarClient.Instance.IsAvailable)
        {
            using var sidecarCts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            bool started = await SidecarClient.Instance.EnsureStartedAsync(sidecarCts.Token);
            line($"sidecar 启动：{(started ? "成功" : "失败: " + SidecarClient.Instance.LastError)}");
            if (started)
            {
                try
                {
                    int index = Math.Min(19, chapters.Count - 1);
                    string text = await source.GetChapterTextAsync(book.BookId, chapters[index], sidecarCts.Token);
                    int pua = CountPua(text);
                    line($"sidecar 第 {index + 1} 章：{text.Length} 字，PUA {pua}");
                    line("  开头：" + Preview(text));
                    if (text.Length < 100) fail("sidecar 正文过短");
                    if (pua > 0) fail("sidecar 正文含 PUA 字符");
                }
                catch (Exception ex)
                {
                    fail("sidecar 正文失败：" + ex.Message);
                }
            }
        }

        // 网页回退路径（字体映射）
        try
        {
            var web = new FanqieSource(SourceDefinition.Builtin("fanqie", "番茄小说", 1500, useSidecar: false));
            using var webCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            string text = await web.GetChapterTextAsync(book.BookId, chapters[0], webCts.Token);
            int pua = CountPua(text);
            line($"网页回退第 1 章：{text.Length} 字，PUA {pua}");
            line("  开头：" + Preview(text));
            if (text.Length < 50) fail("番茄网页回退正文过短");
            if (pua > 0) fail("番茄网页回退仍有 PUA 字符");
        }
        catch (Exception ex)
        {
            line("网页回退：" + ex.Message);
        }
    }

    private static async Task TestZonghengAsync(Action<string> line, Action<string> fail)
    {
        var def = SourceDefinition.Builtin("zongheng", "纵横小说", 1200);
        var source = new ZonghengSource(def);

        OnlineBookInfo? book = null;
        foreach (string keyword in new[] { "斗罗大陆", "剑来", "雪中悍刀行" })
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var results = await source.SearchAsync(keyword, 1, cts.Token);
            line($"搜索「{keyword}」-> {results.Count} 本");
            if (results.Count > 0)
            {
                book = results[0];
                line($"  选中：{book.Name} / {book.Author} / id={book.BookId} / {book.WordCount} 字");
                break;
            }
        }

        if (book == null)
        {
            fail("纵横搜索没有结果");
            return;
        }

        try
        {
            using var infoCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var info = await source.GetBookInfoAsync(book.BookId, infoCts.Token);
            line($"详情：{info?.Name} / {info?.Author} / {info?.WordCount} 字 / {info?.Category}");
            if (info == null || info.Name.Length == 0) fail("纵横详情为空");
        }
        catch (Exception ex)
        {
            fail("纵横详情失败：" + ex.Message);
        }

        using var catalogCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var chapters = await source.GetCatalogAsync(book.BookId, catalogCts.Token);
        line($"目录：{chapters.Count} 章，第一章「{chapters[0].Title}」");
        if (chapters.Count == 0)
        {
            fail("纵横目录为空");
            return;
        }

        var free = chapters.FirstOrDefault(c => !c.IsVip);
        if (free == null)
        {
            fail("纵横目录没有免费章节");
        }
        else
        {
            using var contentCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            string text = await source.GetChapterTextAsync(book.BookId, free, contentCts.Token);
            int cjk = CountCjk(text);
            int pua = CountPua(text);
            line($"免费章 #{free.Index}「{free.Title}」：{text.Length} 字，中文 {cjk}，PUA {pua}");
            line("  开头：" + Preview(text));
            if (text.Length < 100 || cjk < 30) fail("纵横免费正文异常");
            if (pua > 0) fail("纵横正文含 PUA 字符");
        }

        var vip = chapters.FirstOrDefault(c => c.IsVip);
        if (vip == null)
        {
            line("目录未标记VIP章节（可能全书免费），跳过付费检测");
        }
        else
        {
            bool refused = false;
            var vipChapters = chapters.Where(c => c.IsVip).Take(6).ToList();
            foreach (var item in vipChapters)
            {
                try
                {
                    using var vipCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    string text = await source.GetChapterTextAsync(book.BookId, item, vipCts.Token);
                    line($"目录标记收费的章 #{item.Index} 实际可读 {text.Length} 字（data-prescription=0）");
                }
                catch (Exception ex) when (ex.Message.Contains("付费", StringComparison.Ordinal) ||
                                           ex.Message.Contains("订阅", StringComparison.Ordinal))
                {
                    line($"付费章 #{item.Index} 已拒绝：{Preview(ex.Message)}");
                    refused = true;
                    break;
                }
                catch (Exception ex)
                {
                    line($"付费章 #{item.Index} 请求失败：{Preview(ex.Message)}");
                }
            }
            if (!refused)
                line("当前书未触发付费墙（data-prescription 均为 0），跳过在线付费检测");
        }

        // 用固定 HTML 验证 data-prescription 判断，避免依赖某一本书是否真的上了付费墙
        try
        {
            ZonghengSource.ParseChapterHtml(
                "<div class=\"content\" data-prescription=\"1\">试读内容</div>");
            fail("纵横 data-prescription=1 未被识别");
        }
        catch (Exception ex) when (ex.Message.Contains("付费", StringComparison.Ordinal))
        {
            line("data-prescription=1 识别：OK");
        }

        string parsed = ZonghengSource.ParseChapterHtml(
            "<div class=\"content\" data-prescription=\"0\"><p>第一段</p><p>第二段</p></div>");
        if (!parsed.Contains("第一段", StringComparison.Ordinal) ||
            !parsed.Contains("第二段", StringComparison.Ordinal))
            fail("纵横正文 HTML 解析失败");
        else
            line("data-prescription=0 正文解析：OK");

        var discover = (IDiscoverSource)source;
        using var sectionCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var sections = await discover.GetSectionsAsync(sectionCts.Token);
        line("书库栏目：" + string.Join(" / ", sections.Select(s => s.Name)));
        if (sections.Count == 0)
        {
            fail("纵横书库栏目为空");
            return;
        }

        try
        {
            using var freeCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var freeBooks = await discover.GetSectionBooksAsync("free", 1, freeCts.Token);
            line($"免费书库：{freeBooks.Count} 本");
            if (freeBooks.Count > 0)
                line($"  第一本：{freeBooks[0].Name} / {freeBooks[0].Author} / {freeBooks[0].WordCount} 字");
            if (freeBooks.Count == 0) fail("纵横免费书库为空");

            var freePage2 = await discover.GetSectionBooksAsync("free", 2, freeCts.Token);
            line($"免费书库第 2 页：{freePage2.Count} 本");
            if (freePage2.Count == 0) fail("纵横免费书库第 2 页为空");
            else if (freeBooks.Count > 0 && freeBooks[0].BookId == freePage2[0].BookId)
                fail("纵横免费书库分页重复");
        }
        catch (Exception ex)
        {
            fail("纵横免费书库失败：" + ex.Message);
        }

        try
        {
            using var updateCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var updateBooks = await discover.GetSectionBooksAsync("update", 1, updateCts.Token);
            line($"最新更新：{updateBooks.Count} 本");
            if (updateBooks.Count > 0)
                line($"  第一本：{updateBooks[0].Name} / {updateBooks[0].Author}");
            if (updateBooks.Count == 0) fail("纵横最新更新为空");
        }
        catch (Exception ex)
        {
            fail("纵横最新更新失败：" + ex.Message);
        }
    }

    private static async Task TestDiscoverAsync(Action<string> line, Action<string> fail)
    {
        var qimao = new QimaoSource(SourceDefinition.Builtin("qimao", "七猫小说", 1200));
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
        {
            var sections = await qimao.GetSectionsAsync(cts.Token);
            line($"七猫书库栏目：{sections.Count} 个");
            if (sections.Count == 0)
            {
                fail("七猫书库栏目为空");
            }
            else
            {
                var books = await qimao.GetSectionBooksAsync(sections[0].Id, 1, cts.Token);
                line($"七猫「{sections[0].Name}」：{books.Count} 本");
                if (books.Count > 0)
                    line($"  第一本：{books[0].Name} / {books[0].Author} / {books[0].WordCount} 字 / {books[0].LastChapter}");
                if (books.Count == 0) fail("七猫书库首页为空");

                var page2 = await qimao.GetSectionBooksAsync(sections[0].Id, 2, cts.Token);
                line($"七猫第 2 页：{page2.Count} 本");
                if (page2.Count == 0) fail("七猫书库第 2 页为空");
            }
        }

        var fanqie = new FanqieSource(SourceDefinition.Builtin("fanqie", "番茄小说", 1500, useSidecar: false));
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
        {
            var sections = await fanqie.GetSectionsAsync(cts.Token);
            line($"番茄书库栏目：{sections.Count} 个，前三个：{string.Join(" / ", sections.Take(3).Select(s => s.Name))}");
            if (sections.Count == 0)
            {
                fail("番茄书库栏目为空");
            }
            else
            {
                var section = sections.FirstOrDefault(s => s.Id.StartsWith("cat:", StringComparison.Ordinal)) ?? sections[0];
                var books = await fanqie.GetSectionBooksAsync(section.Id, 1, cts.Token);
                line($"番茄「{section.Name}」：{books.Count} 本");
                if (books.Count > 0)
                    line($"  第一本：{books[0].Name} / {books[0].Author} / {books[0].WordCount} 字");
                if (books.Count == 0) fail("番茄书库首页为空");

                var page2 = await fanqie.GetSectionBooksAsync(section.Id, 2, cts.Token);
                line($"番茄「{section.Name}」第 2 页：{page2.Count} 本");
                if (page2.Count == 0) fail("番茄书库第 2 页为空");

                var rankBooks = await fanqie.GetSectionBooksAsync("rank:1:10", 1, cts.Token);
                line($"番茄榜单兜底：{rankBooks.Count} 本");
                if (rankBooks.Count == 0) fail("番茄榜单兜底为空");
            }
        }
    }

    private static void TestHistoryStore(Action<string> line, Action<string> fail)
    {
        string key = HistoryStore.OnlineKey("test-source", "test-book");
        HistoryStore.Remove(key);

        HistoryStore.Touch(new HistoryEntry
        {
            Key = key,
            SourceId = "test-source",
            BookId = "test-book",
            BookName = "测试书",
            Author = "测试作者",
            Chapter = 2,
            ChapterTitle = "第三章",
            Page = 1,
            TotalChapters = 10,
            Skin = "word"
        });
        HistoryStore.Reload();

        var loaded = HistoryStore.Find(key);
        if (loaded == null || loaded.Chapter != 2 || loaded.Page != 1 || loaded.BookName != "测试书")
        {
            fail("历史保存/重载失败");
            return;
        }
        line($"保存并重载：{loaded.BookName} 第 {loaded.Chapter + 1} 章 第 {loaded.Page + 1} 页");

        HistoryStore.Touch(new HistoryEntry
        {
            Key = key,
            SourceId = "test-source",
            BookId = "test-book",
            BookName = "测试书",
            Author = "测试作者",
            Chapter = 3,
            ChapterTitle = "第四章",
            Page = 0,
            TotalChapters = 10,
            Skin = "word"
        });
        HistoryStore.Reload();

        if (HistoryStore.All.Count(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) != 1)
        {
            fail("历史去重失败");
            return;
        }
        loaded = HistoryStore.Find(key);
        if (loaded == null || loaded.Chapter != 3)
        {
            fail("历史更新失败");
            return;
        }
        line("更新并去重：OK");

        HistoryStore.Remove(key);
        HistoryStore.Reload();
        if (HistoryStore.Find(key) != null)
        {
            fail("历史删除失败");
            return;
        }
        line("删除历史：OK");
    }

    private static async Task TestCustomAsync(Action<string> line, Action<string> fail)
    {
        int port = Random.Shared.Next(31000, 39000);
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                string path = context.Request.Url?.AbsolutePath ?? "";
                string json = path switch
                {
                    "/search" => """{"data":{"books":[{"book_id":"1","book_name":"测试书","author":"测试作者","intro":"简介","word_count":1234}]}}""",
                    "/book/1" => """{"data":{"chapters":[{"id":"c1","title":"第1章 开始","words":100},{"id":"c2","title":"第2章 继续","words":100}]}}""",
                    "/chapter/1/c1" => """{"data":{"content":"第一段测试内容。\n第二段测试内容。"}}""",
                    _ => """{"error":"not found"}"""
                };
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                context.Response.ContentType = "application/json; charset=utf-8";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        });

        try
        {
            var def = new SourceDefinition
            {
                Id = "custom-test",
                Name = "本地测试书源",
                Kind = "custom",
                Search = new EndpointSpec
                {
                    Url = $"http://127.0.0.1:{port}/search?kw={{keyword}}&page={{page}}",
                    Format = "json",
                    ListPath = "data.books",
                    IdField = "book_id",
                    TitleField = "book_name",
                    AuthorField = "author",
                    IntroField = "intro",
                    WordsField = "word_count"
                },
                Catalog = new EndpointSpec
                {
                    Url = $"http://127.0.0.1:{port}/book/{{bookId}}",
                    Format = "json",
                    ListPath = "data.chapters",
                    IdField = "id",
                    TitleField = "title",
                    WordsField = "words"
                },
                Content = new EndpointSpec
                {
                    Url = $"http://127.0.0.1:{port}/chapter/{{bookId}}/{{chapterId}}",
                    Format = "json",
                    ContentPath = "data.content"
                }
            };

            var source = new CustomSource(def);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var books = await source.SearchAsync("测试", 1, cts.Token);
            line($"搜索：{books.Count} 本，第一本「{(books.Count > 0 ? books[0].Name : "-")}」");
            if (books.Count != 1 || books[0].Name != "测试书") fail("自定义搜索解析失败");

            var chapters = await source.GetCatalogAsync("1", cts.Token);
            line($"目录：{chapters.Count} 章");
            if (chapters.Count != 2) fail("自定义目录解析失败");

            string text = await source.GetChapterTextAsync("1", chapters[0], cts.Token);
            line($"正文：{text.Length} 字，{Preview(text)}");
            if (!text.Contains("第一段测试内容")) fail("自定义正文解析失败");
        }
        finally
        {
            listener.Stop();
            listener.Close();
            try
            {
                await server.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // ignore
            }
        }
    }

    private static void TestSourceStore(Action<string> line, Action<string> fail)
    {
        if (SourceStore.Find("zongheng") == null)
            fail("纵横内置书源未注册");
        else
            line("纵横内置书源：OK");

        var definition = SourceStore.CreateCustom();
        definition.Name = "持久化测试书源";
        definition.Search.Url = "https://example.com/search?q={keyword}";
        definition.Headers["X-Test"] = "1";
        SourceStore.Update(definition);
        SourceStore.Reload();

        var loaded = SourceStore.Find(definition.Id);
        if (loaded == null || loaded.Name != definition.Name ||
            loaded.Search.Url != definition.Search.Url ||
            !loaded.Headers.TryGetValue("X-Test", out string? header) || header != "1")
        {
            fail("书源保存/重载失败");
            return;
        }
        line($"保存并重载：{loaded.Name} / {loaded.Search.Url}");

        SourceStore.Remove(definition.Id);
        SourceStore.Reload();
        if (SourceStore.Find(definition.Id) != null)
        {
            fail("书源删除失败");
            return;
        }
        line("删除书源：OK");
    }

    private static int CountCjk(string text)
    {
        int count = 0;
        foreach (char c in text)
            if (c >= '\u4E00' && c <= '\u9FFF') count++;
        return count;
    }

    private static int CountPua(string text)
    {
        int count = 0;
        foreach (char c in text)
            if (c >= '\uE000' && c <= '\uF8FF') count++;
        return count;
    }

    private static string Preview(string text)
    {
        string value = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return value.Length > 100 ? value[..100] : value;
    }
}
