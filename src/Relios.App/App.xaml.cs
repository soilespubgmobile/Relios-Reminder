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
            Store store;
            RestoreRecoveryResult recovery;
            try
            {
                var databasePath=Recovery.ActiveDatabase(DataFolder);
                recovery=Recovery.RecoverInterrupted(databasePath);
                store=new Store(databasePath);
                try {store.Snapshot();} catch {store.Dispose();throw;}
            }
            catch(Exception openError)
            {
                Log(openError);
                if(MessageBox.Show("Veri dosyası açılamadı.\n\n"+openError.Message+"\n\nBir tam yedekten kurtarmak ister misin? Mevcut dosyalar yerinde korunur.",
                    "Relios · Yedekten kurtar",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
                {Shutdown(1);return;}
                ApplyTheme("Graphite");
                var target=Recovery.RescueTarget(DataFolder);
                var dialog=new RestoreWindow(target,true);
                if(dialog.ShowDialog()!=true || dialog.Prepared is not {} prepared){Shutdown(1);return;}
                using(prepared)Recovery.ActivateRescue(prepared);
                store=new Store(Recovery.ActiveDatabase(DataFolder));
                recovery=new RestoreRecoveryResult(RestoreRecoveryOutcome.Restored);
            }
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
        var keys = new[]
        {
            "Bg", "Panel", "Line", "Fg", "Muted", "Accent", "AccentText", "Hover", "Good", "Warn", "Bad",
            "Sidebar", "Input", "Surface", "Selected", "SelectedText", "BorderStrong", "Pressed",
            "AccentHover", "AccentPressed", "Disabled", "DisabledText", "ScrollThumb", "ScrollThumbHover", "DangerSurface"
        };
        if(SystemParameters.HighContrast)
        {
            // Keep list text (including status and secondary columns) on the system window surface.
            // A distinct Highlight outline/marker identifies selection without hiding those columns.
            foreach (var key in keys)
                Current.Resources[key] = key switch
                {
                    "Bg" or "Panel" or "Sidebar" or "Input" or "Surface" or "Hover" or "Selected" or
                    "Pressed" or "Disabled" or "DangerSurface" => SystemColors.WindowBrush,
                    "Accent" or "AccentHover" or "AccentPressed" or "ScrollThumbHover" => SystemColors.HighlightBrush,
                    "AccentText" => SystemColors.HighlightTextBrush,
                    _ => SystemColors.WindowTextBrush
                };
            return;
        }
        var colors = light
            ? new[] // Soft Slate
            {
                "#EFF2F6", "#FFFFFF", "#CCD6E2", "#243144", "#4E5F73", "#315F91", "#FFFFFF", "#E3EAF2", "#315E45", "#735522", "#8E3F47",
                "#E5EAF1", "#FFFFFF", "#F7F9FB", "#DCE7F4", "#243144", "#6C7D93", "#D7E0EB",
                "#284F7A", "#23456B", "#E4E9EF", "#536174", "#6C7D93", "#4E5F73", "#F4E6E8"
            }
            : new[] // Graphite
            {
                "#141A22", "#1B232D", "#354252", "#E8EEF5", "#B6C2D0", "#A7C8EF", "#112439", "#283542", "#ABD5BC", "#E0C591", "#E5AFB1",
                "#10151C", "#151C25", "#202A35", "#243C53", "#E8EEF5", "#7A8EA8", "#303F50",
                "#BCD7F5", "#90B8E6", "#202832", "#AAB5C4", "#7A8EA8", "#B6C2D0", "#38282F"
            };
        if (name == "Midnight") colors = new[]
        {
            "#10141B", "#171E29", "#2F3E53", "#E9EFF7", "#B9C6D8", "#B0C9ED", "#11243E", "#253345", "#ABD5C3", "#E3CAA0", "#E7B2BE",
            "#0C1017", "#111923", "#1D2735", "#263D57", "#E9EFF7", "#7A8EAA", "#2E4056",
            "#C5D9F5", "#9ABBEB", "#1D2835", "#ADBCD0", "#7A8EAA", "#B9C6D8", "#382735"
        };
        if (name == "Warm Paper") colors = new[]
        {
            "#EEEAE3", "#FCFAF6", "#D2C7B9", "#352F27", "#5F5548", "#68543B", "#FFFFFF", "#E3DCD1", "#365C40", "#6A4D20", "#8B4141",
            "#E5DFD5", "#FFFFFF", "#F4F0E9", "#DDD5C8", "#352F27", "#806E57", "#D9D0C2",
            "#58462F", "#4D3C27", "#E5DED4", "#5E5548", "#806E57", "#5F5548", "#F0E1DC"
        };
        for (int i = 0; i < keys.Length; i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i])!);
            brush.Freeze();
            Current.Resources[keys[i]] = brush;
        }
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
