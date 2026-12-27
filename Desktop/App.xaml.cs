using System.Windows;
using System.Windows.Media;

namespace FileCycle;
public partial class App:Application
{
    Mutex? mutex;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        mutex=new(true,@"Local\FileCycle-"+System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value,out bool owner);
        if(!owner){MessageBox.Show("FileCycle 已启动，请查看托盘。\nFileCycle is running in the tray.");Shutdown();return;}
        var home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FileCycle");
        var main=new Shell(home);MainWindow=main;
        main.Show();
        if(e.Args.Contains("--tray"))main.Hide();
    }
    public static void Theme(bool dark)
    {
        string[] names=["Canvas","Card","Ink","Muted","Line","Secondary","Selected","Accent","Amber"];
        string[] colors=dark?["#131B28","#1D2939","#F2F6FD","#AABACE","#344256","#29384C","#184945","#49DABD","#FFBA73"]:
            ["#F4F7FA","#FFFFFF","#18283C","#637289","#DFE6EE","#EDF2F7","#D6F4EE","#087D6D","#AC540B"];
        for(int i=0;i<names.Length;i++)Current.Resources[names[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
    }
}
