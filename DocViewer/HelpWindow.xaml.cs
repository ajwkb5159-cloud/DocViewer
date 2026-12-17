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
                    new() { Keys = "七猫 / 番茄 / 纵横 / 起点", Text = "支持搜索、目录、正文和书库/榜单浏览" },
                    new() { Keys = "流畅翻章", Text = "按方向预取相邻章节，连点后优先显示目标页，换书或退出清空缓存" },
                    new() { Keys = "番茄小说全文", Text = "优先读取完整章节；只拿到试读时停在上一页，不展示试读片段" },
                    new() { Keys = "付费 / 会员章节", Text = "可在“管理书源”里用各网站官方页面登录；只显示账号本来有权查看的完整章节，不会破解，也不会代你购买或订阅。起点已购章节按官方页面正常显示的文字读取，遇到只给试读、字体保护或验证页时停在提示页，不显示乱码。番茄网页只给试读时仍会停在上一页" },
                    new() { Keys = "书源管理", Text = "Ctrl+L → 管理书源，可以开关书源、调整请求间隔、添加自己的书源；七猫、番茄、纵横、起点可在这里登录和退出" }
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
                    new() { Keys = "正文", Text = "只显示完整章节。试读会停在上一页，临时加载失败可按 Ctrl+R 重试" },
                    new() { Keys = "本地记录", Text = "只保存读到哪里、阅读历史、书源设置和加密后的登录状态，不保存小说正文" },
                    new() { Keys = "网络", Text = "只会连接你选择的小说网站，不会发到别的地方" }
                }
            }
        };
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
