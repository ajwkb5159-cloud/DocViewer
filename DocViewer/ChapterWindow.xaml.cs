using System.Windows;
using System.Windows.Input;
using DocViewer.Core;

namespace DocViewer;

public partial class ChapterWindow : Window
{
    private sealed class Item
    {
        public int Index { get; init; }
        public string Number { get; init; } = "";
        public string Title { get; init; } = "";
        public string Count { get; init; } = "";
    }

    public event EventHandler<int>? ChapterSelected;

    private readonly Book _book;
    private readonly List<Item> _all = new();
    private int _lastSelected;

    public ChapterWindow(Book book, int current)
    {
        InitializeComponent();
        _book = book;
        BookTitle.Text = book.Name;

        for (int i = 0; i < book.Chapters.Count; i++)
        {
            var chapter = book.Chapters[i];
            int chars = chapter.IsLoaded
                ? chapter.Paragraphs.Where(p => !p.IsHeading).Sum(p => p.Text.Length)
                : chapter.WordCount;
            _all.Add(new Item
            {
                Index = i,
                Number = (i + 1).ToString(),
                Title = chapter.Title,
                Count = chars > 0 ? $"{chars:N0} 字" : "—"
            });
        }

        FilterBox.TextChanged += (_, _) => Fill(FilterBox.Text.Trim());
        ChapterList.MouseDoubleClick += (_, _) => Choose();
        ChapterList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Choose();
                e.Handled = true;
            }
        };

        Loaded += (_, _) =>
        {
            Fill("");
            _lastSelected = Math.Clamp(current, 0, Math.Max(0, ChapterList.Items.Count - 1));
            if (ChapterList.Items.Count > 0)
            {
                ChapterList.SelectedIndex = _lastSelected;
                ChapterList.ScrollIntoView(ChapterList.Items[_lastSelected]);
            }
            FilterBox.Focus();
        };
    }

    private void Fill(string filter)
    {
        var items = string.IsNullOrEmpty(filter)
            ? _all
            : _all.Where(x => x.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        ChapterList.ItemsSource = items;
        HintText.Text = string.IsNullOrEmpty(filter)
            ? $"共 {items.Count} 章 · 双击或回车跳转"
            : $"匹配 {items.Count} 项";
    }

    private void Choose()
    {
        if (ChapterList.SelectedItem is Item item)
            ChapterSelected?.Invoke(this, item.Index);
    }
}
