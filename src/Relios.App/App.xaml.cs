using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Relios.Core;

namespace Relios.App;

public partial class App : Application
{
    private LocalInstance? instance;
    private static readonly object LogGate=new();
    public static string DataFolder { get; private set; } = "";
    public static bool Portable { get; private set; }
    public static string LogFile => Path.Combine(DataFolder,"error.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // An isolated child-process probe used by Windows CI; it never opens user data.
        if(e.Args.Length>0 && e.Args[0]=="--activation-probe")
        {
            if(e.Args.Length!=2 || !Guid.TryParseExact(e.Args[1],"N",out var probe)){Shutdown(2);return;}
            using var probeInstance=new LocalInstance(@"Local\ReliosSmoke_"+probe.ToString("N"),()=>{});
            Shutdown(!probeInstance.IsPrimary && LocalInstance.SignalExisting(probeInstance.Name,TimeSpan.FromSeconds(3))?0:1);
            return;
        }
        if(e.Args.Length>0&&string.Equals(e.Args[0],"--smoke-test",StringComparison.OrdinalIgnoreCase))
        {
            if(e.Args.Length!=2){Shutdown(2);return;}
            DataFolder=Path.Combine(Path.GetTempPath(),"ReliosSmoke-"+Guid.NewGuid().ToString("N"));
            Dispatcher.BeginInvoke(new Action(()=>Shutdown(SmokeTests.Run(e.Args[1],DataFolder))));
            return;
        }
        try
        {
            Portable = e.Args.Contains("--portable",StringComparer.OrdinalIgnoreCase);
            DataFolder = Portable ? Path.Combine(AppContext.BaseDirectory,"Data") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ReliosReminder");
            // Per-user, per-session instance; no administrator privileges or services.
            instance = new LocalInstance(@"Local\ReliosReminder_" + Environment.UserName,()=>Dispatcher.BeginInvoke(new Action(()=>
            {
                if(MainWindow is MainWindow main)main.ShowMain();
            })));
            if(!instance.IsPrimary)
            {
                if(!e.Args.Contains("--tray",StringComparer.OrdinalIgnoreCase) && !LocalInstance.SignalExisting(instance.Name,TimeSpan.FromSeconds(3)))
                    MessageBox.Show("Relios Reminder zaten çalışıyor. Penceresi henüz açılamadı; saatin yanındaki simgeden açabilirsin.","Relios Reminder");
                Shutdown();return;
            }
            var databasePath=Path.Combine(DataFolder,"reminders.db");
            var recovery=Recovery.RecoverInterrupted(databasePath);
            var store = new Store(databasePath);
            try
            {
                ApplyTheme(store.Setting("theme","Graphite"));
                MainWindow = new MainWindow(store,restored:recovery.Outcome==RestoreRecoveryOutcome.Restored);
                if(recovery.Outcome!=RestoreRecoveryOutcome.None || !e.Args.Contains("--tray",StringComparer.OrdinalIgnoreCase)) MainWindow.Show();
                if(recovery.Outcome!=RestoreRecoveryOutcome.None)
                    MessageBox.Show(MainWindow,recovery.Outcome==RestoreRecoveryOutcome.Restored
                        ? "Önceki geri yükleme tamamlanmış. Hatırlatmalar duraklatıldı; tarihlerini gözden geçirerek istediğini etkinleştirebilirsin."
                        : "Önceki geri yükleme tamamlanmamış. İşlem öncesindeki verilerinle devam ediliyor.","Geri yükleme durumu",MessageBoxButton.OK,MessageBoxImage.Information);
            }
            catch { store.Dispose(); throw; }
        }
        catch(Exception ex)
        {
            Log(ex);
            MessageBox.Show("Relios Reminder başlatılamadı. Verilerin silinmedi.\n\n"+ex.Message,"Başlatma hatası",MessageBoxButton.OK,MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    public static void ApplyTheme(string name)
    {
        bool light = name == "Soft Slate";
        if(name=="Sistem")
        {
            try { light = Convert.ToInt32(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",0)) != 0; } catch { light=false; }
        }
        var keys=new[]{"Bg","Panel","Line","Fg","Muted","Accent","AccentText","Hover","Good","Warn","Bad"};
        if(SystemParameters.HighContrast)
        {
            var brushes=new[]{SystemColors.WindowBrush,SystemColors.WindowBrush,SystemColors.WindowTextBrush,SystemColors.WindowTextBrush,SystemColors.WindowTextBrush,SystemColors.HighlightBrush,SystemColors.HighlightTextBrush,SystemColors.ControlBrush,SystemColors.WindowTextBrush,SystemColors.WindowTextBrush,SystemColors.WindowTextBrush};
            for(int i=0;i<keys.Length;i++)Current.Resources[keys[i]]=brushes[i];
            return;
        }
        var colors=light?new[]{"#EFF1F4","#F9FAFB","#D6DBE2","#303944","#586575","#4A6485","#FFFFFF","#E1E7EF","#456C56","#826530","#965050"}:new[]{"#181B21","#232831","#343B46","#DEE3EA","#9DA6B4","#8CA7C7","#18212D","#303845","#89A995","#C3AA7D","#C58B8B"};
        if(name=="Midnight")colors=new[]{"#101216","#1B1E25","#303640","#D9DDE4","#9FA9B8","#91A7C4","#141C27","#2A3240","#89A995","#C3AA7D","#C58B8B"};
        if(name=="Warm Paper")colors=new[]{"#EAE6DF","#F5F2EC","#D6CFC3","#393631","#625D55","#685A49","#FFFFFF","#E0D9CE","#456C56","#826530","#965050"};
        for(int i=0;i<keys.Length;i++) Current.Resources[keys[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i])!);
    }

    public static void Log(Exception ex)
    {
        lock(LogGate)try
        {
            if(string.IsNullOrWhiteSpace(DataFolder)) return;
            Directory.CreateDirectory(DataFolder);
            // Keep only the application's own error log bounded.
            if(File.Exists(LogFile)&&new FileInfo(LogFile).Length>512*1024) File.Move(LogFile,LogFile+".old",true);
            var message=ex.Message.Replace('\r',' ').Replace('\n',' ');
            if(message.Length>2000)message=message[..2000];
            File.AppendAllText(LogFile,$"{DateTimeOffset.Now:O} {ex.GetType().Name}: {message}\n");
        } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose(); base.OnExit(e);
    }
}
