using FileCycle.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

namespace FileCycle;

public partial class Shell : Window
{
    public readonly ShellModel VM;
    string T(string zh, string en) => VM.T(zh, en);
    readonly Forms.NotifyIcon? tray;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool quitting, modal;
    public Shell(string home, bool test = false)
    {
        App.Theme(false); InitializeComponent();
        VM = new(home); DataContext = VM;
        VM.Refresh += Render;
        if (!test)
        {
            tray = new() { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application, Visible = true, Text = "FileCycle" };
            tray.DoubleClick += (_, _) => Reveal(); tray.BalloonTipClicked += (_, _) => { Reveal(); VM.Go(Page.Due); };
            VM.Notify += text => tray.ShowBalloonTip(6000, T("到期提醒", "FileCycle"), text, Forms.ToolTipIcon.Info);
            timer.Tick += async (_, _) => { if (!modal) await VM.Pulse(); };
        }
        Loaded += async (_, _) => { Render(); await VM.Start(); if (!test) timer.Start(); };
        Closing += (_, e) =>
        {
            if (!quitting && !test && VM.Ready && VM.Settings.Tray) { Hide(); e.Cancel = true; return; }
            if (VM.Busy) { e.Cancel = true; VM.Cancel(); quitting = true; return; }
            timer.Stop(); tray?.Dispose(); VM.Dispose();
        };
    }
    void Reveal() { Show(); WindowState = WindowState.Normal; Activate(); }
    void PauseClick(object sender, RoutedEventArgs e) { VM.Pause(); Pause.Content = VM.Paused ? T("继续", "Resume") : T("暂停", "Pause"); }
    void CancelClick(object sender, RoutedEventArgs e) => VM.Cancel();
    Brush B(string key) => key.StartsWith('#') ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(key)) : (Brush)FindResource(key);
    TextBlock Text(string text, double size = 14, string color = "Ink", bool bold = false, double bottom = 0) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = B(color),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Margin = new(0, 0, 0, bottom),
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    static StackPanel Stack(params UIElement[] children)
    {
        var s = new StackPanel(); foreach (var c in children) s.Children.Add(c); return s;
    }
    static StackPanel Line(params UIElement[] children)
    {
        var s = Stack(children); s.Orientation = Orientation.Horizontal; s.VerticalAlignment = VerticalAlignment.Center; return s;
    }
    static DockPanel Split(UIElement left, FrameworkElement right)
    {
        var d = new DockPanel(); DockPanel.SetDock(right, Dock.Right); right.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(right); d.Children.Add(left); return d;
    }
    Border Card(UIElement child, double pad = 19, double bottom = 14) => new()
    {
        Child = child,
        Padding = new(pad),
        Background = B("Card"),
        Margin = new(0, 0, 0, bottom),
        CornerRadius = new(14),
        BorderBrush = B("Line"),
        BorderThickness = new(1)
    };
    static ScrollViewer Scroll(UIElement child) => new() { Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    Button Btn(string text, Action click, bool primary = false, string? symbol = null)
    {
        var b = new Button { Content = text, Margin = new(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = text };
        if (symbol != null) b.Content = Line(Glyph(symbol, 15, primary ? "#FFFFFF" : "Ink"), Text("  " + text, 13, primary ? "#FFFFFF" : "Ink", true));
        if (primary) { b.Background = B("#087F71"); b.Foreground = Brushes.White; }
        b.Click += (_, _) => click(); return b;
    }
    TextBlock Glyph(string symbol, double size, string color) => new() { Text = symbol, FontFamily = new("Segoe MDL2 Assets"), Foreground = B(color), FontSize = size, VerticalAlignment = VerticalAlignment.Center };
    Button NavItem(int i, string code)
    {
        bool selected = (int)VM.Page == i;
        string color = selected ? "#64E9CE" : "#BDCDDD";
        var b = Btn(VM.Pages[i], () => VM.Go((Page)i)); b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Content = Split(Line(Glyph(code, 17, color), Text("    " + VM.Pages[i], 14, color, selected)),
            Text(i == 2 && VM.Upcoming.Length > 0 ? VM.Upcoming.Length.ToString() : "", 12, "#71E5CD", true));
        b.Margin = new(0, 2, 0, 2); b.Padding = new(14, 13, 10, 13); b.Background = selected ? B("#204652") : Brushes.Transparent;
        return b;
    }
    void Render()
    {
        if (quitting) { Dispatcher.BeginInvoke(Close); return; }
        App.Theme(VM.Settings.Dark);
        Pause.Content = T("暂停", "Pause"); Cancel.Content = T("取消", "Cancel");
        Message.Foreground = B(VM.Error == null ? "Muted" : "Amber");
        if (!VM.Ready)
        {
            if(VM.Error!=null)Body.Content=Card(Stack(Text(T("无法打开本地索引","Cannot open local index"),18,"Amber",true,12),Wrap(VM.Error)));
            return;
        }
        if (tray != null)
        {
            tray.ContextMenuStrip?.Dispose();
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(T("打开", "Open"), null, (_, _) => Reveal());
            menu.Items.Add(VM.Monitoring ? T("暂停监控", "Pause monitoring") : T("继续监控", "Resume monitoring"), null, (_, _) => { if (VM.IsIdle) VM.ToggleWatch(); });
            menu.Items.Add(T("退出", "Exit"), null, (_, _) => { quitting = true; Close(); }); tray.ContextMenuStrip = menu;
        }
        Nav.Children.Clear(); Tools.Children.Clear(); NavFooter.Children.Clear();
        string[] codes = ["\uE80F", "\uE896", "\uE7ED", "\uE8C8", "\uE9D5", "\uE81C"];
        for (int i = 0; i < 6; i++) Nav.Children.Add(NavItem(i, codes[i]));
        NavFooter.Children.Add(NavItem(6, "\uE713"));
        var watch = Btn("", VM.ToggleWatch); watch.Margin = new(0, 16, 0, 0); watch.Background = B("#1C354C");
        watch.Content = Line(Text("●   ", 12, VM.Monitoring ? "#5FE4BF" : "#F3C479"), Text(VM.Monitoring ? T("暂停监控", "Pause watch") : T("继续监控", "Resume watch"), 13, "#ECF6FF"));
        NavFooter.Children.Add(watch);
        int page = (int)VM.Page;
        Heading.Text = VM.Pages[page];
        Description.Text = new[]{T("先看保留期限，再决定文件的去向","Review retention before moving files"),
            T("选择文件查看操作，移动前可检查目标路径","Select a file to preview actions"),
            T("已到期及未来 72 小时内到期的文件","Expired or due in the next 72 hours"),
            T("按大小、SHA-256 与逐字节比对确认，排除硬链接","Size, SHA-256 and byte checks · hard links excluded"),
            T("从上到下，采用第一条匹配的已启用规则","First enabled match wins, from top to bottom"),
            T("清理区不自动清空，选择记录查看校验信息","Recovery files stay until you decide"),
            T("数据只保存在这台电脑上","All data stays on this computer")}[page];
        Foot.Text = T($"本地离线    ·    {VM.Settings.Roots.Count} 个目录    ·    {(VM.Monitoring ? "监控已启用" : "已暂停")}", $"Offline    ·    {VM.Settings.Roots.Count} folders    ·    {(VM.Monitoring ? "Watch on" : "Paused")}");
        if (page <= 2)
        {
            Tools.Children.Add(Btn(T("刷新", "Refresh"), async () => await VM.Scan(), false, "\uE72C"));
            Tools.Children.Add(Btn(T("添加目录", "Add folder"), () => Folder(false), true, "\uE710"));
        }
        if (page == 3) Tools.Children.Add(Btn(T("扫描重复文件", "Find duplicates"), async () => await VM.FindDuplicates(), true, "\uE721"));
        if (page == 4) Tools.Children.Add(Btn(T("新建规则", "New rule"), () => EditRule(-1), true, "\uE710"));
        if (page == 6) Tools.Children.Add(Btn(T("添加目录", "Add folder"), () => Folder(false), true, "\uE710"));
        Body.Content = VM.Page switch { Page.Home => Overview(), Page.Rules => Rules(), Page.Settings => Preferences(), Page.History => Log(), _ => Inbox() };
    }
    readonly string[] palette = ["#4A83ED", "#9C78E4", "#10AB95", "#F2A44C", "#DC7192", "#7991AD"];
    static Grid Columns(double first, params FrameworkElement[] items)
    {
        var g = new Grid();
        for (int i = 0; i < items.Length; i++)
        {
            g.ColumnDefinitions.Add(new() { Width = new(i == 0 ? first : 1, GridUnitType.Star) });
            var item = items[i]; Grid.SetColumn(item, i);
            if (i < items.Length - 1) item.Margin = new(0, 0, 14, item.Margin.Bottom);
            g.Children.Add(item);
        }
        return g;
    }
    Border Metric(string icon, string title, string number, string detail, string color)
    {
        var cap = Line(Glyph(icon, 17, color), Text("  " + title, 14, "Muted", true)); cap.Margin = new(0, 0, 0, 8);
        return Card(Stack(cap, Text(number, 28, "Ink", true, 5), Text(detail, 12, "Muted")));
    }
    FrameworkElement Overview()
    {
        var panel = Stack();
        if (VM.Settings.Roots.Count == 0)
        {
            var intro = Stack(Text(T("从一个文件夹开始", "Start with one folder"), 24, "#FFFFFF", true, 12),
             Text(T("先添加目录，再启用保留规则。到期时由你决定如何处理。", "Pick a folder and enable a rule. You decide what happens when files expire."), 14, "#DAF3F0", false, 24),
             Line(Btn(T("下载", "Downloads"), () => Folder(false, true)), Btn(T("桌面", "Desktop"), () => Folder(false, false)), Btn(T("其他目录", "Browse"), () => Folder(false))));
            var hero = Card(intro, 29); hero.Background = B("#115B5B"); panel.Children.Add(hero);
        }
        panel.Children.Add(Columns(1,
            Metric("\uEDA2", T("监控占用", "Tracked"), Format.Size(VM.Total), T($"{VM.Rows.Length:N0} 个文件", $"{VM.Rows.Length:N0} files"), "Accent"),
            Metric("\uE7ED", T("已到期", "Expired"), VM.Expired.ToString("N0"), Format.Size(VM.ExpiredBytes) + T($"  ·  另有 {VM.Upcoming.Length - VM.Expired} 个即将到期", $"  ·  {VM.Upcoming.Length - VM.Expired} due soon"), "Amber"),
            Metric("\uE8C8", T("重复内容预计可省", "Potential savings"), Format.Size(VM.Savings), T("实际已释放  0 B", "Confirmed freed  0 B"), "#9072DA")));
        var legend = Stack(); var chart = new Grid { Height = 156, Width = 156, Margin = new(0, 6, 16, 0) };
        chart.Children.Add(new Ellipse { Stroke = B("Secondary"), StrokeThickness = 16, Margin = new(4) });
        double angle = -90;
        for (int i = 0; i < 6; i++)
        {
            long n = VM.Categories[i];
            var item = Split(Line(Text("●  ", 12, palette[i]), Text(VM.Types[i], 13)), Text(Format.Size(n), 13, "Muted"));
            item.Margin = new(0, 4, 0, 4); legend.Children.Add(item);
            if (n == 0) continue;
            double span = Math.Min(359.99, 360.0 * n / VM.Total);
            Point At(double a) => new(78 + 66 * Math.Cos(a * Math.PI / 180), 78 + 66 * Math.Sin(a * Math.PI / 180));
            var fig = new PathFigure { StartPoint = At(angle) };
            fig.Segments.Add(new ArcSegment(At(angle + span), new(66, 66), 0, span > 180, SweepDirection.Clockwise, true));
            chart.Children.Add(new System.Windows.Shapes.Path { Stroke = B(palette[i]), StrokeThickness = 16, Data = new PathGeometry([fig]) });
            angle += span;
        }
        var label = Stack(Text(T("文件总数", "Files"), 12, "Muted"), Text(VM.Rows.Length.ToString("N0"), 21, "Ink", true));
        label.HorizontalAlignment = HorizontalAlignment.Center; label.VerticalAlignment = VerticalAlignment.Center; chart.Children.Add(label);
        var distribution = new DockPanel(); DockPanel.SetDock(chart, Dock.Left); distribution.Children.Add(chart); distribution.Children.Add(legend);
        var types = Card(Stack(Text(T("空间分布", "Storage mix"), 17, "Ink", true, 14), distribution));
        var decisions = Stack(Text(T("下一步", "Up next"), 17, "Ink", true, 12));
        foreach (var (page, title, amount, ic) in new[]{
            (Page.Due,T("查看提醒","Review due"),VM.Upcoming.Length.ToString("N0"),"\uE823"),
            (Page.History,T("归档","Archived"),Format.Size(VM.ArchiveBytes),"\uE8B7"),
            (Page.History,T("清理区","Recovery"),Format.Size(VM.BinBytes),"\uE74D"),
            (Page.Duplicates,T("重复文件","Duplicates"),VM.Duplicates.Length.ToString("N0"),"\uE8C8")})
        {
            var b = Btn(title, () => VM.Go(page)); b.Margin = new(0, 3, 0, 3); b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Content = Split(Line(Glyph(ic, 15, "Accent"), Text("   " + title, 14)), Text(amount + "    ›", 13, "Muted", true)); decisions.Children.Add(b);
        }
        panel.Children.Add(Columns(1.24, types, Card(decisions)));
        var recent = Stack(Split(Text(T("最近发现", "Recently added"), 17, "Ink", true), Btn(T("打开收件箱  →", "View inbox  →"), () => VM.Go(Page.Inbox))));
        foreach (var row in VM.Rows.Take(3))
        {
            var top = Split(Text(row.Name, 14, "Ink", true), Text(row.Size + "      " + row.Modified, 13, "Muted"));
            top.Margin = new(0, 15, 0, 3); recent.Children.Add(top);
        }
        if (!VM.Rows.Any()) recent.Children.Add(Text(T("暂无文件。新文件写入完成后会显示在这里。", "No files yet. New files appear after writing finishes."), 14, "Muted"));
        panel.Children.Add(Card(recent)); return Scroll(panel);
    }
}

