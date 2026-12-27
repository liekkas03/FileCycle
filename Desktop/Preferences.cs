using System.Windows;
using System.Windows.Controls;
using FileCycle.Core;
using Microsoft.Win32;

namespace FileCycle;

public partial class Shell
{
    async void Folder(bool archive, bool? known = null)
    {
        var path = new TextBox();
        if (known != null) try { path.Text = Paths.Suggested(known.Value); } catch (Exception e) { MessageBox.Show(this, e.Message); return; }
        var browse = Btn(T("浏览", "Browse"), () =>
        {
            var picker = new OpenFolderDialog();
            if (picker.ShowDialog() == true) path.Text = picker.FolderName;
        });
        if (!Dialog(archive ? T("归档位置", "Archive location") : T("添加监控目录", "Watch folder"),
            Stack(Wrap(archive ? T("只影响之后的归档。", "Only future archives use this location.") :
            T("包含子目录。仅添加你有权管理的本地文件夹。", "Includes subfolders. Choose a local folder you manage.")), Split(path, browse)), T("确认", "Confirm"))) return;
        var folder = Path.TrimEndingDirectorySeparator(path.Text.Trim());
        await VM.Save(() =>
        {
            Paths.Watch(folder, VM.Db);
            if (VM.Settings.Roots.Any(r => Paths.Under(folder, r) || Paths.Under(r, folder))) throw new IOException(T("目录重叠", "Overlapping folders"));
            if (archive) VM.Settings.Archive = folder; else VM.Settings.Roots.Add(folder);
        }, true);
    }
    FrameworkElement Rules()
    {
        var panel = Stack(); var rules = VM.Settings.Rules;
        for (int index = 0; index < rules.Count; index++)
        {
            int i = index; var r = rules[i];
            var buttons = Line();
            if (i > 0) buttons.Children.Add(Btn("↑", async () => await VM.Save(() => { rules.RemoveAt(i); rules.Insert(i - 1, r); })));
            buttons.Children.Add(Btn(T("编辑", "Edit"), () => EditRule(i)));
            buttons.Children.Add(Btn(r.Enabled ? T("停用", "Disable") : T("启用", "Enable"), async () => await VM.Save(() => rules[i] = r with { Enabled = !r.Enabled }), !r.Enabled));
            buttons.Children.Add(Btn(T("移除", "Remove"), async () =>
            {
                if (Dialog(T("移除规则", "Remove rule"), Wrap(r.Name), T("确认", "Confirm"))) await VM.Save(() => rules.RemoveAt(i));
            }));
            var title = Text($"{i + 1:00}     {VM.RuleName(r.Name)}    ·    {r.Days} " + T("天", "days"), 17, r.Enabled ? "Accent" : "Ink", true, 8);
            var desc = Text((r.Modified ? T("修改时间", "Modified") : T("首次发现", "Discovery")) + "   ·   " + r.Extensions + "   " + r.Keyword + (r.AutoArchive ? T("  自动归档", "  Auto archive") : ""), 13, "Muted");
            panel.Children.Add(Card(Split(Stack(title, desc), buttons)));
        }
        if (rules.Count == 0) panel.Children.Add(Card(Wrap(T("新建规则来设置保留期限。", "Add a rule to start tracking deadlines."))));
        return Scroll(panel);
    }
    async void EditRule(int i)
    {
        var rules = VM.Settings.Rules;
        var r = i < 0 ? new Rule("", Enabled: true) : rules[i];
        var form = Stack();
        TextBox Field(string label, string value)
        {
            var box = new TextBox { Text = value, Margin = new(0, 0, 0, 9) };
            form.Children.Add(Text(label, 13, "Muted", false, 3)); form.Children.Add(box); return box;
        }
        var name = Field(T("规则名称", "Name"), VM.RuleName(r.Name));
        var ext = Field(T("扩展名（空格分隔，留空匹配全部）", "Extensions (space separated, blank for all)"), r.Extensions);
        var keyword = Field(T("文件名包含", "Name contains"), r.Keyword);
        var folder = Field(T("目录路径包含", "Folder contains"), r.Folder);
        var min = Field(T("最小字节数", "Minimum bytes"), r.Min.ToString());
        var max = Field(T("最大字节数（可留空）", "Maximum bytes (optional)"), r.Max == long.MaxValue ? "" : r.Max.ToString());
        var days = Field(T("保留天数（0 至 36500）", "Days to keep (0 to 36500)"), r.Days.ToString());
        var modified = new CheckBox { Content = T("按文件修改时间计算，默认按首次发现", "Use modification time instead of discovery"), IsChecked = r.Modified };
        var auto = new CheckBox { Content = T("到期自动归档（还须在设置中开启）", "Auto archive on expiry (also enable in Settings)"), IsChecked = r.AutoArchive };
        var enabled = new CheckBox { Content = T("启用此规则", "Enable rule"), IsChecked = r.Enabled };
        form.Children.Add(modified); form.Children.Add(auto); form.Children.Add(enabled);
        var error = Wrap("", "Amber"); form.Children.Add(error);
        Rule? next = null;
        if (!Dialog(T("保留规则", "Retention rule"), form, T("保存", "Save"), () =>
        {
            long hi = long.MaxValue;
            if (name.Text.Trim() == "" || !long.TryParse(min.Text, out long lo) || lo < 0 ||
                (max.Text != "" && !long.TryParse(max.Text, out hi)) || lo > hi ||
                !int.TryParse(days.Text, out int n) || n < 0 || n > 36500)
            { error.Text = T("请检查名称、大小范围和天数。", "Check name, size limits and days."); return false; }
            next = new(name.Text.Trim(), ext.Text.Trim(), n, enabled.IsChecked == true, modified.IsChecked == true, keyword.Text, folder.Text, lo, hi, auto.IsChecked == true);
            return true;
        })) return;
        await VM.Save(() => { if (i < 0) rules.Insert(0, next!); else rules[i] = next!; });
    }
    FrameworkElement Preferences()
    {
        var s = VM.Settings;
        var folders = Stack(Text(T("监控目录", "Watched folders"), 17, "Ink", true, 12));
        foreach (var root in s.Roots) folders.Children.Add(Split(Wrap(root), Btn(T("停止监控", "Remove"), async () => await VM.Save(() => s.Roots.Remove(root), true))));
        folders.Children.Add(Split(Stack(Text(T("归档位置", "Archive destination"), 14, "Muted", true, 5), Wrap(VM.Db.Archive)), Btn(T("更改", "Change"), () => Folder(true))));
        folders.Children.Add(Wrap(T("清理区    ", "Recovery    ") + VM.Db.Bin, "Muted"));
        var options = Stack(Split(Text(T("偏好设置", "Preferences"), 17, "Ink", true), Line(Btn(T("English", "中文"), async () => await VM.Save(() => s.English = !s.English)),
            Btn(s.Dark ? T("浅色", "Light") : T("深色", "Dark"), async () => await VM.Save(() => s.Dark = !s.Dark)))));
        void Option(string title, bool value, Action<bool> change)
        {
            var box = new CheckBox { Content = title, IsChecked = value };
            box.Click += async (_, _) => { bool check = box.IsChecked == true; await VM.Save(() => change(check)); };
            options.Children.Add(box);
        }
        Option(T("关闭窗口后在托盘运行", "Keep running in the tray when closed"), s.Tray, b => s.Tray = b);
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using var startup = Registry.CurrentUser.OpenSubKey(key);
        Option(T("登录 Windows 时启动", "Start at sign-in"), startup?.GetValue("FileCycle") != null, b =>
        {
            using var run = Registry.CurrentUser.CreateSubKey(key);
            if (b) run.SetValue("FileCycle", $"\"{Environment.ProcessPath}\" --tray"); else run.DeleteValue("FileCycle", false);
        });
        Option(T("允许标记为自动归档的规则到期后直接移动文件", "Allow rules marked for auto archive to move expired files without prompting"), s.Auto, b => s.Auto = b);
        var excluded = Stack(Text(T("永久排除路径", "Excluded paths") + "  ·  " + s.Excluded.Count, 17, "Ink", true, 9));
        foreach (var path in s.Excluded) excluded.Children.Add(Split(Wrap(path), Btn(T("重新索引", "Include"), async () => await VM.Save(() => s.Excluded.Remove(path), true))));
        return Scroll(Stack(Card(folders), Card(options), Card(excluded)));
    }
}
