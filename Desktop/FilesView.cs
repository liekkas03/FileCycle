using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using FileCycle.Core;

namespace FileCycle;

public partial class Shell
{
    TextBlock Wrap(string text, string color = "Ink")
    {
        var block = Text(text, 14, color, false, 9); block.TextWrapping = TextWrapping.Wrap; return block;
    }
    bool Dialog(string title, FrameworkElement content, string accept, Func<bool>? valid = null)
    {
        var w = new Window
        {
            Owner = this,
            Title = title,
            Width = 570,
            MaxHeight = Math.Min(740, SystemParameters.WorkArea.Height - 20),
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = B("Card"),
            Foreground = B("Ink"),
            FontFamily = FontFamily,
            ShowInTaskbar = false
        };
        var cancel = Btn(T("取消", "Cancel"), () => w.DialogResult = false); cancel.IsCancel = true;
        var buttons = Line(cancel, Btn(accept, () => { if (valid?.Invoke() != false) w.DialogResult = true; }, true));
        buttons.HorizontalAlignment = HorizontalAlignment.Right; buttons.Margin = new(0, 14, 0, 0);
        var panel = Stack(Text(title, 21, "Ink", true, 17), content, buttons);
        panel.Margin = new(24); w.Content = Scroll(panel);
        modal = true; try { return w.ShowDialog() == true; } finally { modal = false; }
    }
    FrameworkElement Details(Operation op)
    {
        var items = Stack(Wrap(VM.Kind(op.Kind) + "   ·   " + Format.Size(op.Source.Mark.Length) + "   ·   " + T("规则  ", "Rule  ") + VM.RuleName(op.Rule), "Accent"),
            Text(T("源文件", "Source"), 12, "Muted", false, 3), Wrap(op.Source.Path), Text(T("目标位置", "Destination"), 12, "Muted", false, 3),
            Wrap(op.Target), Text("SHA-256", 12, "Muted", false, 3), Wrap(op.Digest));
        if (op.Keeper != null) items.Children.Add(Wrap(T("保留副本    ", "Kept copy    ") + op.Keeper.Path, "Accent"));
        if (op.Error != null) items.Children.Add(Wrap(op.Error, "Amber"));
        if (op.State == Phase.Review && op.Kind != ActionKind.Recycle) items.Children.Add(Wrap(T("同时检查临时副本  ", "Also check staging path  ") + op.Stage, "Amber"));
        if (op.Kind == ActionKind.Recycle) items.Children.Add(Wrap(T("转交 Windows 回收站后，只能从系统回收站尝试恢复。", "After this action restore through the Windows Recycle Bin."), "Amber"));
        return items;
    }
    async void Preview(Func<Job, Operation> prepare)
    {
        Operation? plan = null;
        await VM.Run(T("校验预览", "Verifying preview"), job => plan = prepare(job), false);
        if (plan != null && IsVisible && Dialog(T("操作预览", "Preview"), Details(plan), T("确认", "Confirm") + " · " + VM.Kind(plan.Kind))) await VM.Execute(plan);
    }
    FrameworkElement Inbox()
    {
        var dup = VM.Page == Page.Duplicates;
        var search = new TextBox { Text = VM.Search, ToolTip = T("输入名称或路径后按回车", "Enter a name or path, then press Enter") };
        ComboBox Select(string[] items, int selected) => new() { ItemsSource = items, SelectedIndex = selected, Margin = new(8, 0, 0, 0), Padding = new(9, 7, 9, 7), MinWidth = 106 };
        var filter = Select([T("全部类型", "All types"), .. VM.Types], VM.Filter);
        var order = Select(VM.Settings.English ? ["Default order", "Name", "Largest", "Modified", "Due first"] : ["默认排序", "按名称", "从大到小", "最近修改", "最早到期"], VM.Order);
        async void Query()
        {
            if (!VM.IsIdle) return;
            VM.Search = search.Text; VM.Filter = filter.SelectedIndex; VM.Order = order.SelectedIndex; VM.Offset = 0;
            await VM.Query(); Render();
        }
        search.KeyDown += (_, e) => { if (e.Key == Key.Enter) Query(); };
        filter.SelectionChanged += (_, _) => Query(); order.SelectionChanged += (_, _) => Query();
        var top = Split(search, Line(Btn(T("搜索", "Search"), Query, false, "\uE721"), filter, order));
        var list = new ListBox { Background = Brushes.Transparent, BorderThickness = new(0), ItemTemplate = (DataTemplate)FindResource("FileLine") };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        var rows = VM.Filtered.Skip(VM.Offset).Take(ShellModel.Limit).ToArray();
        list.ItemsSource = rows.Select(x =>
        {
            var e = VM.Db.Files[x.Path];
            var ext = e.Extension.ToUpperInvariant();
            return new
            {
                Badge = ext.Length > 4 ? ext[..4] : ext,
                Title = (e.Pinned ? "★  " : "") + x.Name,
                x.Path,
                x.Size,
                x.Modified,
                When = dup ? $"#{x.Group}   ·   {Format.Size(x.Savings)}" : e.Pinned ? T("已保护", "Protected") : x.Deadline,
                Detail = dup ? T("本组预计可省", "Group savings") : VM.RuleName(x.Rule?.Name ?? T("无规则", "No rule")),
                Color = B(x.Due <= DateTime.UtcNow ? "Amber" : "Accent")
            };
        }).ToArray();
        int count = VM.Filtered.Length;
        var prev = Btn("‹", () => { VM.Offset -= ShellModel.Limit; Render(); }); prev.IsEnabled = VM.Offset > 0;
        var next = Btn("›", () => { VM.Offset += ShellModel.Limit; Render(); }); next.IsEnabled = VM.Offset + rows.Length < count;
        var info = Split(Text(T("文件与路径", "File and path") + "      " + (count == 0 ? "0" : $"{VM.Offset + 1}–{VM.Offset + rows.Length} / {count:N0}"), 13, "Muted"),
            Line(Text(T("大小   ·   修改时间   ·   ", "Size   ·   Modified   ·   ") + (dup ? T("分组", "Group") : T("期限", "Deadline")), 13, "Muted"), prev, next));
        info.Margin = new(0, 9, 0, 6);
        var actions = Line();
        actions.Margin = new(0, 10, 0, 0);
        list.SelectionChanged += (_, _) =>
        {
            actions.Children.Clear(); if (list.SelectedIndex < 0) return;
            var r = rows[list.SelectedIndex];
            var e = VM.Db.Files[r.Path];
            actions.Children.Add(Btn(e.Pinned ? T("取消保护", "Unpin") : dup ? T("保留此份", "Keep this") : T("置顶保护", "Pin"), async () => await VM.Decide(r, 0)));
            if (!e.Pinned)
            {
                actions.Children.Add(Btn(T("延长 7 天", "+7 days"), async () => await VM.Decide(r, 1)));
                actions.Children.Add(Btn(T("永久排除", "Exclude"), async () =>
                {
                    if (Dialog(T("停止跟踪此路径", "Exclude this path"), Wrap(e.Path), T("排除", "Exclude"))) await VM.Decide(r, 2);
                }));
                foreach (var kind in new[] { ActionKind.Archive, ActionKind.Quarantine })
                    actions.Children.Add(Btn(VM.Kind(kind), () => Preview(j =>
                    {
                        var keeper = dup ? VM.Duplicates.Where(x => x.Group == r.Group && x.Path != r.Path)
                            .Select(x => VM.Db.Files[x.Path]).OrderByDescending(f => f.Pinned).First() : null;
                        return VM.Moves.Preview(e, kind, j, keeper);
                    }), kind == ActionKind.Archive));
            }
        };
        var d = new DockPanel();
        foreach (var item in new FrameworkElement[] { top, info, actions })
        {
            DockPanel.SetDock(item, item == actions ? Dock.Bottom : Dock.Top); d.Children.Add(item);
        }
        if (rows.Length > 0) d.Children.Add(list);
        else
        {
            var empty = Stack(Glyph(dup ? "\uE8C8" : "\uE8FB", 38, "Accent"), Text(T("这里暂时没有文件", "Nothing here yet"), 18, "Ink", true, 7),
                Wrap(dup ? T("点击右上方扫描，只有内容完全一致的文件会列出。", "Start a scan to see identical copies.") : T("检查筛选条件、监控目录和已启用的规则。", "Check your filters, folders and rules."), "Muted"));
            empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center; d.Children.Add(empty);
        }
        return Card(d, 15, 0);
    }
    FrameworkElement Log()
    {
        var panel = Stack();
        if (VM.History.Length == 0) panel.Children.Add(Card(Wrap(T("还没有操作。归档或移入清理区后，可在这里恢复。", "No history yet. Restore archived and quarantined files here."))));
        const int limit = 30;
        foreach (var op in VM.History.Skip(logOffset).Take(limit))
        {
            var buttons = Line(Btn(T("详情", "Details"), () => Dialog(T("操作详情", "Details"), Details(op), T("关闭", "Close"))));
            if (VM.Moves.Active(op))
            {
                if (op.Kind == ActionKind.Quarantine) buttons.Children.Add(Btn(T("送回收站", "Recycle"), () => Preview(j => VM.Moves.Undo(op, j, true))));
                buttons.Children.Add(Btn(T("撤销并恢复", "Restore"), () => Preview(j => VM.Moves.Undo(op, j)), true));
            }
            var title = Stack(Text(op.Source.Name, 16, "Ink", true, 7), Text($"{op.Time.ToLocalTime():g}    ·    {VM.Kind(op.Kind)}    ·    {VM.State(op.State)}", 13, op.State == Phase.Complete ? "Accent" : "Amber"));
            panel.Children.Add(Card(Stack(Split(title, buttons), Text(op.Target, 12, "Muted"))));
        }
        var paging = Line();
        if (logOffset > 0) paging.Children.Add(Btn("‹", () => { logOffset -= limit; Render(); }));
        if (logOffset + limit < VM.History.Length) paging.Children.Add(Btn("›", () => { logOffset += limit; Render(); }));
        panel.Children.Add(paging); return Scroll(panel);
    }
    int logOffset;
}
