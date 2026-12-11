using System.Windows;
using DocViewer.Core;
using DocViewer.Skins;

namespace DocViewer;

public partial class HelpWindow : Window
{
    private sealed class HelpItem
    {
        public string Keys { get; init; } = "";
        public string Text { get; init; } = "";
    }

    private sealed class HelpSection
    {
        public string Title { get; init; } = "";
        public List<HelpItem> Items { get; init; } = new();
    }

    public HelpWindow(IBookSkin skin)
    {
        InitializeComponent();
        SubtitleText.Text = SkinName(skin) + " 外壳 · 阅读、书库与进度";
        Sections.ItemsSource = BuildSections();
    }

    private static string SkinName(IBookSkin skin)
    {
        return skin.Kind switch
        {
            SkinKind.Excel => "Excel",
            SkinKind.Pdf => "PDF",
            _ => "Word"
        };
    }

    private static List<HelpSection> BuildSections()
    {
        return new List<HelpSection>
        {
            new()
            {
                Title = "阅读与翻页",
                Items = new List<HelpItem>
                {
                    new() { Keys = "滚轮 / PageDown / → / ↓", Text = "下一页；到章末自动进入下一章" },
                    new() { Keys = "PageUp / ← / ↑", Text = "上一页" },
                    new() { Keys = "Home / End", Text = "本章第一页 / 最后一页" },
                    new() { Keys = "Ctrl+F", Text = "打开文档目录，可输入章节名快速查找" }
                }
            },
            new()
            {
                Title = "打开小说",
                Items = new List<HelpItem>
                {
                    new() { Keys = "Ctrl+O", Text = "打开电脑里的文档" },
                    new() { Keys = "拖入窗口", Text = "把文档直接拖进窗口打开" },
                    new() { Keys = "Ctrl+L", Text = "文件检索：搜索小说、浏览书库、查看阅读历史" },
                    new() { Keys = "Ctrl+R", Text = "重新加载当前章节（在线章节加载失败时使用）" }
                }
            },
            new()
            {
                Title = "显示与外壳",
                Items = new List<HelpItem>
                {
                    new() { Keys = "Ctrl+1 / Ctrl+2 / Ctrl+3", Text = "切换 Word / Excel / PDF 外观" },
                    new() { Keys = "Ctrl+0", Text = "恢复到默认大小" },
                    new() { Keys = "Ctrl+滚轮 / Ctrl+加号 / Ctrl+减号", Text = "放大 / 缩小，三种外观都支持" },
                    new() { Keys = "功能区 A+ / A-", Text = "调整正文字号并重新排版" },
                    new() { Keys = "F1", Text = "打开这个快捷键说明" },
                    new() { Keys = "右键菜单", Text = "切换外观、窗口置顶、查看快捷键说明、退出" }
                }
            },
            new()
            {
                Title = "阅读历史与进度",
                Items = new List<HelpItem>
                {
                    new() { Keys = "自动保存", Text = "翻页、跳章、切换外观时，记录当前小说、章节和页码" },
                    new() { Keys = "下次启动", Text = "自动回到上次关闭时看到的位置" },
                    new() { Keys = "Ctrl+L → 阅读历史", Text = "查看多本小说的进度，双击即可继续阅读" }
                }
            },
            new()
            {
                Title = "在线小说",
                Items = new List<HelpItem>
                {
                    new() { Keys = "七猫 / 番茄 / 纵横", Text = "支持搜索、目录、正文和书库/榜单浏览" },
                    new() { Keys = "流畅翻章", Text = "读到新章节后，会自动准备好前后各 3 章；关闭软件后自动清空" },
                    new() { Keys = "番茄小说全文", Text = "优先读取全文；读取失败时，自动改用网页上能显示的部分" },
                    new() { Keys = "付费 / 会员章节", Text = "不会破解；如果你有账号，可以在书源设置里填写自己的登录信息" },
                    new() { Keys = "书源管理", Text = "Ctrl+L → 管理书源，可以打开或关闭书源、填写登录信息、添加自己的书源" }
                }
            },
            new()
            {
                Title = "Excel 外观排版",
                Items = new List<HelpItem>
                {
                    new() { Keys = "正文位置", Text = "正文放在「事项内容」列，在单元格里自动换行" },
                    new() { Keys = "行高", Text = "按内容自动调整，再按表格可用高度分页" },
                    new() { Keys = "超长段落", Text = "自动拆成带「（续）」的续行，不会被裁掉" },
                    new() { Keys = "缩放", Text = "Ctrl+滚轮可放大缩小表格，底部会显示当前比例" }
                }
            },
            new()
            {
                Title = "隐私",
                Items = new List<HelpItem>
                {
                    new() { Keys = "正文", Text = "按章实时获取，不下载整本小说；前后几章只是临时准备，关闭软件后清空" },
                    new() { Keys = "本地记录", Text = "只保存读到哪里、阅读历史和书源设置，不保存小说正文" },
                    new() { Keys = "网络", Text = "只会连接你选择的小说网站，不会发到别的地方" }
                }
            }
        };
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
