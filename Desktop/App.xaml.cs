using System.Windows;
using System.Windows.Media;

namespace FileCycle;

public partial class App : Application
{
    Mutex? mutex;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--self-check"))
        {
            CheckPackage();
            return;
        }
        mutex = new(true, @"Local\FileCycle-" + System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value, out bool owner);
        if (!owner) { MessageBox.Show("FileCycle 已启动，请查看托盘。\nFileCycle is running in the tray."); Shutdown(); return; }
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileCycle");
        var main = new Shell(home); MainWindow = main;
        main.Show();
        if (e.Args.Contains("--tray")) main.Hide();
    }
    async void CheckPackage()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var root = Directory.CreateTempSubdirectory("FileCycle-Smoke-");
        var main = new Shell(root.FullName, true);
        main.Show();
        for (int i = 0; i < 300 && !main.VM.IsIdle && main.VM.Error == null; i++) await Task.Delay(50);
        var ok = main.IsLoaded && main.VM.IsIdle && main.VM.Error == null && main.VM.Rows.Length == 0;
        main.Close();
        if (!main.VM.Busy && root.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
            && root.Name.StartsWith("FileCycle-Smoke-") && !root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            root.Delete(true);
        Shutdown(ok ? 0 : 1);
    }
    public static void Theme(bool dark)
    {
        string[] names = ["Canvas", "Card", "Ink", "Muted", "Line", "Secondary", "Selected", "Accent", "Amber"];
        string[] colors = dark ? ["#131B28", "#1D2939", "#F2F6FD", "#AABACE", "#344256", "#29384C", "#184945", "#49DABD", "#FFBA73"] :
            ["#F4F7FA", "#FFFFFF", "#18283C", "#637289", "#DFE6EE", "#EDF2F7", "#D6F4EE", "#087D6D", "#AC540B"];
        for (int i = 0; i < names.Length; i++) Current.Resources[names[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
    }
}
