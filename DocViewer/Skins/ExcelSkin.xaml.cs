using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DocViewer.Core;

namespace DocViewer.Skins;

public partial class ExcelSkin : UserControl, IBookSkin
{
    private const double HeaderHeight = 24;
    private const double TableHeaderHeight = 40;
    private const double DefaultRowHeight = 40;
    private const double TextColumnWidth = 520;
    private const double TextContentWidth = TextColumnWidth - 5 - 4 - 1;

    private static readonly string[] Titles = { "序号", "事项内容", "状态", "负责人", "截止日期", "备注" };
    private static readonly string[] Statuses = { "进行中", "已完成", "待跟进" };
    private static readonly string[] Owners = { "王磊", "李静", "张伟", "陈晨", "赵敏" };

    private readonly ScaleTransform _sheetScale = new(1, 1);
    private double _zoom = 1.0;

    public event EventHandler<double>? ZoomRequested;
    public event EventHandler<int>? FontStepRequested;
    public event EventHandler<PageNav>? PageNavRequested;
    public event EventHandler? OpenRequested;
    public event EventHandler? NavRequested;
    public event EventHandler? HelpRequested;

    public ExcelSkin()
    {
        InitializeComponent();
        SheetGrid.RenderTransformOrigin = new Point(0, 0);
        SheetGrid.RenderTransform = _sheetScale;
    }

    public SkinKind Kind => SkinKind.Excel;
    public string FileName => "2026年Q4部门工作台账.xlsx";
    public string WindowSuffix => " - Excel";
    public string IconName => "excel.ico";

    public double PageViewportHeight => Math.Max(200,
        SheetGrid.ActualHeight / ClampZoom(_zoom) - HeaderHeight - TableHeaderHeight);
    public double FitZoom => 1.0;
    public double ViewZoom => _zoom;

    public PaginateConfig CreateConfig(double fontScale, double zoom) => new()
    {
        RowsMode = true,
        Height = Math.Max(120, ViewHeight(zoom) - HeaderHeight - TableHeaderHeight - 2),
        Width = TextContentWidth,
        BodyFamily = "等线",
        BodySize = 14 * fontScale,
        BodyLine = 18.5 * fontScale,
        MeasureRow = (text, heading) => MeasureRow(text, heading, fontScale)
    };

    private static double ClampZoom(double zoom) => Math.Clamp(zoom, 0.4, 2.5);

    // 表格用 RenderTransform 做视觉缩放，布局尺寸不变；可视区域换算成缩放前的尺寸，
    // 这样补白行列正好铺满窗口，分页也能按缩放后的可用高度装下正文。
    private double ViewWidth(double zoom) => Math.Max(200, SheetGrid.ActualWidth) / ClampZoom(zoom);
    private double ViewHeight(double zoom) => Math.Max(200, SheetGrid.ActualHeight) / ClampZoom(zoom);

    private static double MeasureRow(string text, bool heading, double fontScale)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("等线"),
            FontSize = 14 * fontScale,
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18.5 * fontScale,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        block.Measure(new Size(TextContentWidth, double.PositiveInfinity));
        return Math.Ceiling(block.DesiredSize.Height) + 4;
    }

    private int _nextCell, _nextRow;
    private double _columnsWidth = -1;

    // Stable column order allows us to reuse the borders and text blocks of the previous sheet.
    private int PrepareGrid(double viewWidth)
    {
        _nextCell = _nextRow = 0;
        if (viewWidth == _columnsWidth && SheetGrid.ColumnDefinitions.Count > 0)
        {
            if (SheetGrid.Children.Count > 0 && SheetGrid.Children[SheetGrid.Children.Count - 1] is not Border { Child: TextBlock })
                SheetGrid.Children.RemoveAt(SheetGrid.Children.Count - 1);
            return SheetGrid.ColumnDefinitions.Count;
        }
        _columnsWidth = viewWidth;
        SheetGrid.Children.Clear();
        SheetGrid.RowDefinitions.Clear();
        SheetGrid.ColumnDefinitions.Clear();
        // 固定列宽，右侧补空白列把窗口铺满（真实 Excel 的观感）
        double[] widths = { 38, 50, TextColumnWidth, 86, 78, 104, 110 };
        double usedWidth = 0;
        foreach (var w in widths)
        {
            SheetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            usedWidth += w;
        }
        int extra = 0;
        while (usedWidth + 110 < viewWidth - 4)
        {
            SheetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            usedWidth += 110;
            extra++;
        }
        if (viewWidth - usedWidth > 20)
        {
            SheetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(20, viewWidth - usedWidth)) });
            extra++;
        }
        return 7 + extra;
    }

    private void TrimGrid()
    {
        int cells = SheetGrid.Children.Count - _nextCell;
        if (cells > 0) SheetGrid.Children.RemoveRange(_nextCell, cells);
        int rows = SheetGrid.RowDefinitions.Count - _nextRow;
        if (rows > 0) SheetGrid.RowDefinitions.RemoveRange(_nextRow, rows);
    }

    public void Render(IReadOnlyList<PageLine> lines, PageStatus status)
    {
        _zoom = ClampZoom(status.Zoom);
        _sheetScale.ScaleX = _zoom;
        _sheetScale.ScaleY = _zoom;
        ZoomText.Text = $"{Math.Round(_zoom * 100):0}%";

        int columns = PrepareGrid(ViewWidth(_zoom));

        // 列标行
        AddRow(HeaderHeight);
        AddCell(0, 0, "", headerRow: true, rowHeader: true);
        for (int c = 0; c < columns - 1; c++)
            AddCell(0, c + 1, ColumnName(c), headerRow: true);

        // 表头（Excel 第 1 行）
        AddRow(TableHeaderHeight);
        AddCell(1, 0, "1", rowHeader: true);
        for (int c = 0; c < 6; c++)
            AddCell(1, c + 1, Titles[c], headerRow: true);
        for (int c = 7; c < columns; c++)
            AddCell(1, c, "", headerRow: true);

        if (status.IsLoading)
        {
            AddStarRow();
            TrimGrid();
            var message = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(status.LoadingText) ? PageStatus.LoadingDots : status.LoadingText,
                FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66)),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(30)
            };
            Grid.SetRow(message, 2);
            Grid.SetColumn(message, 0);
            Grid.SetColumnSpan(message, columns);
            SheetGrid.Children.Add(message);

            NameBox.Text = "";
            FormulaText.Text = "";
            return;
        }

        int firstRow = Math.Max(0, status.FirstRow);
        double usedHeight = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            double height = Math.Max(20, line.RowHeight);
            AddRow(height);
            usedHeight += height;

            int row = 2 + i;
            int number = firstRow + i;

            AddCell(row, 0, (number + 2).ToString(), rowHeader: true);
            AddCell(row, 1, (number + 1).ToString(), fontSize: line.FontSize, lineHeight: line.LineHeight);
            AddCell(row, 2, line.Text, bold: line.IsHeading, fontSize: line.FontSize, lineHeight: line.LineHeight);
            AddCell(row, 3, Statuses[number % Statuses.Length], fontSize: line.FontSize, lineHeight: line.LineHeight);
            AddCell(row, 4, Owners[number % Owners.Length], fontSize: line.FontSize, lineHeight: line.LineHeight);
            AddCell(row, 5, DateText(number), fontSize: line.FontSize, lineHeight: line.LineHeight);
            AddCell(row, 6, number % 7 == 0 ? "已归档" : "—", fontSize: line.FontSize, lineHeight: line.LineHeight);
            for (int c = 7; c < columns; c++)
                AddCell(row, c, "", fontSize: line.FontSize, lineHeight: line.LineHeight);
        }

        // 补空白行，撑满表格
        double available = Math.Max(200, ViewHeight(_zoom)) - HeaderHeight - TableHeaderHeight - 2;
        double remaining = available - usedHeight;
        int filler = 2 + lines.Count;
        while (remaining >= DefaultRowHeight)
        {
            AddFillerRow(filler, firstRow + lines.Count + (filler - (2 + lines.Count)), columns);
            remaining -= DefaultRowHeight;
            filler++;
        }
        if (remaining > 20)
        {
            AddRow(remaining);
            AddFillerRow(filler, firstRow + lines.Count + (filler - (2 + lines.Count)), columns, rowHeightAlreadyAdded: true);
        }

        TrimGrid();
        if (lines.Count > 0)
        {
            var selection = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x21, 0x73, 0x46)),
                BorderThickness = new Thickness(2),
                IsHitTestVisible = false
            };
            Grid.SetRow(selection, 2);
            Grid.SetColumn(selection, 2);
            SheetGrid.Children.Add(selection);
        }

        NameBox.Text = lines.Count > 0 ? "B2" : "";
        FormulaText.Text = lines.Count > 0 ? lines[0].Text : "";
    }

    private void AddFillerRow(int row, int number, int columns, bool rowHeightAlreadyAdded = false)
    {
        if (!rowHeightAlreadyAdded) AddRow(DefaultRowHeight);
        AddCell(row, 0, (number + 2).ToString(), rowHeader: true);
        AddCell(row, 1, (number + 1).ToString());
        for (int c = 2; c < columns; c++) AddCell(row, c, "");
    }

    private static string ColumnName(int index)
    {
        int n = index;
        string name = "";
        while (n >= 0)
        {
            name = (char)('A' + n % 26) + name;
            n = n / 26 - 1;
        }
        return name;
    }

    private static string DateText(int index)
    {
        int month = index % 3 + 10;
        int day = index * 7 % 27 + 1;
        return $"2026/{month:00}/{day:00}";
    }

    private void AddRow(double height) => SetRow(new GridLength(height));
    private void AddStarRow() => SetRow(new GridLength(1, GridUnitType.Star));

    private void SetRow(GridLength height)
    {
        if (_nextRow == SheetGrid.RowDefinitions.Count)
            SheetGrid.RowDefinitions.Add(new RowDefinition { Height = height });
        else if (SheetGrid.RowDefinitions[_nextRow].Height != height)
            SheetGrid.RowDefinitions[_nextRow].Height = height;
        _nextRow++;
    }

    private void AddCell(int row, int column, string text, bool headerRow = false, bool rowHeader = false,
        bool bold = false, double fontSize = 14, double lineHeight = 17.5)
    {
        int index = _nextCell++;
        if (index < SheetGrid.Children.Count &&
            SheetGrid.Children[index] is Border { Child: TextBlock existing })
        {
            existing.Text = text;
            existing.FontSize = rowHeader ? 10.5 : fontSize;
            existing.LineHeight = rowHeader ? 17.5 : lineHeight;
            existing.FontWeight = bold || rowHeader || headerRow ? FontWeights.SemiBold : FontWeights.Normal;
            return;
        }
        var textBlock = new TextBlock
        {
            Text = text,
            FontSize = rowHeader ? 10.5 : fontSize,
            FontFamily = new FontFamily("等线"),
            Foreground = new SolidColorBrush(rowHeader || headerRow
                ? Color.FromRgb(0x40, 0x40, 0x40)
                : Color.FromRgb(0x22, 0x22, 0x22)),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = rowHeader || headerRow ? TextTrimming.CharacterEllipsis : TextTrimming.None,
            LineHeight = rowHeader ? 17.5 : lineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Margin = new Thickness(rowHeader ? 0 : 5, 2, rowHeader ? 0 : 4, 0),
            VerticalAlignment = rowHeader || headerRow ? VerticalAlignment.Center : VerticalAlignment.Top,
            TextAlignment = rowHeader || headerRow || column == 1 ? TextAlignment.Center : TextAlignment.Left,
            ClipToBounds = true
        };

        if (bold || headerRow) textBlock.FontWeight = FontWeights.SemiBold;

        var border = new Border
        {
            Background = rowHeader || headerRow
                ? new SolidColorBrush(Color.FromRgb(0xF6, 0xF6, 0xF6))
                : Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0xD9, 0xD9)),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Child = textBlock,
            ClipToBounds = true
        };

        Grid.SetRow(border, row);
        Grid.SetColumn(border, column);
        SheetGrid.Children.Add(border);
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.ToggleButton clicked || clicked.Parent is not Panel panel) return;
        if (clicked.Content as string == "帮助")
        {
            clicked.IsChecked = false;
            HelpRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        foreach (var child in panel.Children)
        {
            if (child is System.Windows.Controls.Primitives.ToggleButton tab && !ReferenceEquals(tab, clicked))
                tab.IsChecked = false;
        }
        clicked.IsChecked = true;
        if (clicked.Content as string == "文件")
            OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnNoop(object sender, RoutedEventArgs e) { }

    private void OnFind(object sender, RoutedEventArgs e) => NavRequested?.Invoke(this, EventArgs.Empty);

    private void OnFontBigger(object sender, RoutedEventArgs e) => FontStepRequested?.Invoke(this, 1);

    private void OnFontSmaller(object sender, RoutedEventArgs e) => FontStepRequested?.Invoke(this, -1);
}
