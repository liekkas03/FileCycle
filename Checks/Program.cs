using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileCycle;
using FileCycle.Core;
using Page = FileCycle.Page;

internal sealed class Checks : Application
{
    [STAThread]
    public static int Main()
    {
        var app = new Checks { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary { Source = new Uri("/FileCycle;component/Styles.xaml", UriKind.Relative) };
        return app.Run();
    }
    Shell window = null!;
    string root = "", shots = "";
    static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T target) yield return target;
            foreach (var inner in Children<T>(child)) yield return inner;
        }
    }
    static void Click(Window w, string label)
    {
        w.UpdateLayout();
        var btn = Children<Button>(w).FirstOrDefault(b => (string?)b.Tag == label && b.IsEnabled);
        if (btn == null) throw new Exception("Missing button " + label);
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 12000; i++)
        {
            await Task.Delay(30);
            if (window.VM.Error != null) throw new Exception(window.VM.Error);
            if (window.VM.IsIdle && condition()) return;
        }
        throw new TimeoutException(window.VM.Status);
    }
    async Task Form(string trigger, string accept, Action<Window>? edit = null)
    {
        Exception? error = null;
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; int n = 0;
        watch.Tick += (_, _) =>
        {
            if (window.OwnedWindows.Count == 0) { if (++n > 100) watch.Stop(); return; }
            watch.Stop(); var dialog = window.OwnedWindows[0];
            try
            {
                dialog.UpdateLayout(); edit?.Invoke(dialog); Click(dialog, accept);
                if (dialog.IsVisible) throw new Exception("Dialog rejected " + trigger);
                Console.WriteLine("PASS " + trigger + " > " + accept);
            }
            catch (Exception ex) { error = ex; dialog.Close(); }
        };
        watch.Start(); Click(window, trigger); await WaitUntil(() => !watch.IsEnabled);
        if (error != null) throw error;
    }
    void Shot(string name)
    {
        window.UpdateLayout();
        var view = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(shots, name + ".png")); png.Save(file);
    }
    async Task Open()
    {
        window = new Shell(Path.Combine(root, "state"), true);
        window.Show(); await WaitUntil(() => window.VM.Ready);
    }
    async Task Workflow()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(root, "Downloads")).FullName;
        int index = 0;
        foreach (var (name, kib) in new[] { ("项目草稿.pdf", 312), ("封面设计.png", 520), ("会议纪要.docx", 431), ("培训视频.mp4", 1580), ("字体素材.zip", 1224), ("font-backup.zip", 1224), ("Setup.msi", 843), ("读书笔记.md", 4) })
        {
            var p = Path.Combine(inbox, name);
            using (var file = File.Create(p)) file.SetLength(kib * 1024);
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-12 + index++));
        }
        await Open();
        await Form("添加目录", "确认", w => Children<TextBox>(w).First().Text = inbox);
        Require(window.VM.Rows.Length == 8);
        Click(window, "规则管理");
        await Form("新建规则", "保存", w =>
        {
            var boxes = Children<TextBox>(w).ToArray();
            boxes[0].Text = "项目资料"; boxes[1].Text = "pdf zip msi docx"; boxes[6].Text = "7";
            Children<CheckBox>(w).First().IsChecked = true;
        });
        Require(window.VM.Expired >= 2);
        Click(window, "重复文件"); Click(window, "扫描重复文件"); await WaitUntil(() => window.VM.Duplicates.Length == 2);
        Click(window, "总览"); Shot("overview");
        Click(window, "到期提醒"); window.UpdateLayout(); var list = Children<ListBox>(window).First(); list.SelectedIndex = 0;
        Shot("reminders"); string original = window.VM.Filtered[0].Path;
        await Form("移入清理区", "确认 · 移入清理区");
        Require(!File.Exists(original)); window.Close(); await Open();
        Click(window, "历史与恢复");
        await Form("撤销并恢复", "确认 · 恢复");
        Require(File.Exists(original) && window.VM.History.Length == 2);
        Click(window, "设置"); Click(window, "深色"); await WaitUntil(() => window.VM.Settings.Dark);
        Click(window, "English"); await WaitUntil(() => window.VM.Settings.English);
        Click(window, "Inbox"); Shot("inbox-dark"); Console.WriteLine("PASS WPF workflow, restart, bilingual and theme switch");
        window.Close();
    }
    static void Require(bool ok) { if (!ok) throw new Exception("Check failed"); }
    async Task Stress(int count)
    {
        var inbox = Directory.CreateDirectory(Path.Combine(root, "batch" + count)).FullName;
        await Task.Run(() =>
        {
            Parallel.For(0, count / 1000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, d =>
            {
                string dir = Directory.CreateDirectory(Path.Combine(inbox, d.ToString())).FullName;
                for (int i = 0; i < 1000; i++)
                {
                    string file = Path.Combine(dir, i + ".txt"); File.WriteAllText(file, "abc");
                }
            });
        });
        await Task.Delay(2300);
        using (var db = new Store(Path.Combine(root, "state"))) { db.Config.Roots = [inbox]; db.Save(); }
        var ticks = new List<double>(); long peak = 0;
        var process = Process.GetCurrentProcess();
        var heartbeat = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
        var clock = new Stopwatch(); double last = 0;
        heartbeat.Tick += (_, _) => { double time = clock.Elapsed.TotalMilliseconds; ticks.Add(time - last); last = time; process.Refresh(); peak = Math.Max(peak, process.WorkingSet64); };
        clock.Start(); heartbeat.Start();
        await Open(); window.VM.Go(Page.Inbox); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        clock.Stop(); heartbeat.Stop(); ticks.Add(clock.Elapsed.TotalMilliseconds - last);
        process.Refresh(); peak = Math.Max(peak, process.WorkingSet64);
        Require(window.VM.Rows.Length == count && ticks.Count > 1);
        Console.WriteLine($"PASS {count} files | scan+index {window.VM.ScanTime.TotalSeconds:F3} s | window+scan+index+inbox {clock.Elapsed.TotalSeconds:F3} s | sampled peak WS {peak / 1048576d:F1} MiB | 50ms timer n={ticks.Count - 1} p95={ticks.Order().ElementAt((int)(ticks.Count * .95)):F1} ms max={ticks.Max():F1} ms");
        window.Close();
    }
    protected override async void OnStartup(StartupEventArgs e)
    {
        int result = 1;
        var parent = Path.GetFullPath(e.Args.ElementAtOrDefault(1) ?? Path.GetTempPath());
        root = Path.Combine(parent, "FileCycle-check-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            Directory.CreateDirectory(root);
            shots = Directory.CreateDirectory(Path.GetFullPath(e.Args.ElementAtOrDefault(2) ?? "artifacts/screenshots")).FullName;
            if (e.Args.FirstOrDefault() == "stress") { await Stress(10000); await Stress(100000); }
            else await Workflow();
            result = 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); }
        finally
        {
            if (window?.IsVisible == true) window.Close(); if (Directory.Exists(root) && Path.GetDirectoryName(Path.GetFullPath(root)) == Path.TrimEndingDirectorySeparator(parent) && Path.GetFileName(root).StartsWith("FileCycle-check-"))
                await Task.Run(() => Directory.Delete(root, true));
            Shutdown(result);
        }
    }
}



