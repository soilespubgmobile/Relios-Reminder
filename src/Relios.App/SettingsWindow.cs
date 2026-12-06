using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Relios.Core;

namespace Relios.App;

internal sealed class SettingsWindow : Window
{
    private readonly Store store;
    private readonly ComboBox theme;
    private readonly CheckBox sound, topmost, quiet, critical, startup, autoBackup;
    private readonly TextBox volume, repeat, start, end;
    private readonly TextBlock result;
    private readonly TextBlock backupStatus;
    private bool operationRunning, closeAfterOperation;
    private CancellationTokenSource? operationStop;
    internal PreparedRestore? RestoreRequest { get; private set; }
    private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue="ReliosReminder";
    internal SettingsWindow(Store store)
    {
        this.store=store;
        Ui.Window(this,"Relios Reminder · Ayarlar",540,690);
        var p=Ui.Body("Ayarlar","Hatırlatmalar, notlar ve ayarlar bu bilgisayarda saklanır.");
        theme=Ui.Choice(new[]{"Graphite","Soft Slate","Midnight","Warm Paper","Sistem"},store.Setting("theme","Graphite"));
        Ui.Field(p,"Görünüm",theme);
        sound=Ui.Check("Sesli bildirimler",store.Setting("sound_enabled","1")=="1");p.Children.Add(sound);
        volume=Ui.Input(store.Setting("volume","65"),3);Ui.Field(p,"Alarm ses seviyesi (0–100)",volume);
        repeat=Ui.Input(store.Setting("sound_repeat","0"),3);Ui.Field(p,"Sesi yeniden çal (dakika; 0 = kapalı)",repeat);
        topmost=Ui.Check("Alarm penceresini üstte tut",store.Setting("topmost","1")=="1");p.Children.Add(topmost);
        quiet=Ui.Check("Sessiz saatleri kullan",store.Setting("quiet_enabled","0")=="1");p.Children.Add(quiet);
        start=Ui.Input(store.Setting("quiet_start","22:00"),5);Ui.Field(p,"Sessiz saat başlangıcı (SS:DD)",start);
        end=Ui.Input(store.Setting("quiet_end","08:00"),5);Ui.Field(p,"Sessiz saat bitişi (SS:DD)",end);p.Children.Add(Ui.Text("Başlangıç ve bitiş aynıysa tüm gün sessizdir.",12,"Muted"));
        critical=Ui.Check("Kritik alarmlar sessiz saatlerde de sesli uyarır",store.Setting("critical_override","0")=="1");p.Children.Add(critical);
        startup=Ui.Check("Windows oturumu açıldığında başlat",StartupEnabled());p.Children.Add(startup);
        p.Children.Add(Ui.Text("Alarmlar için program açık olmalı. Pencereyi kapatınca saatin yanındaki simgede çalışmayı sürdürür.",12,"Muted"));
        result=Ui.Text("",13,"Muted");p.Children.Add(result);
        var save=new WrapPanel();save.Children.Add(Ui.Button("Kaydet",Save,true));save.Children.Add(Ui.Button("Kapat",Close));save.Children.Add(Ui.Button("Varsayılan ayarlar",Reset));p.Children.Add(save);
        p.Children.Add(Ui.Text("Program verileri",19,"Fg",true));p.Children.Add(Ui.Text("Tam yedek, hatırlatmalarını, notlarını, bekleyen alarmlarını ve ayarlarını birlikte korur.",12,"Muted"));
        autoBackup=Ui.Check("Günlük otomatik Relios veri yedeği (son 30 yedek)",store.Setting("auto_backup","1")=="1");p.Children.Add(autoBackup);
        backupStatus=Ui.Text("",12,"Muted");p.Children.Add(backupStatus);RefreshBackupStatus();
        var data=new WrapPanel();data.Children.Add(Ui.Button("Tam veri yedeği",Backup));data.Children.Add(Ui.Button("Yedekten geri yükle",RestoreBackup));data.Children.Add(Ui.Button("JSON dışa aktar",Export));data.Children.Add(Ui.Button("JSON içe aktar",Import));data.Children.Add(Ui.Button("Kayıtları doğrula",Integrity));data.Children.Add(Ui.Button("Tanılama raporu",Diagnostics));p.Children.Add(data);
        p.Children.Add(Ui.Text("JSON aktarımı hatırlatma tanımlarını taşır; notlar, bekleyen alarmlar, ayarlar ve geçmiş tam veri yedeğinde bulunur. İçe aktarılan görevler yanlış alarm vermemesi için duraklatılır.",12,"Muted"));
        Content=Ui.Scroll(p);
        Closing+=(_,e)=>
        {
            if(!operationRunning)return;
            e.Cancel=true;closeAfterOperation=true;operationStop?.Cancel();
            result.Text="İşlemin güvenli biçimde durması bekleniyor…";
        };
    }
    private static string StartupCommand()=>"\""+Environment.ProcessPath+"\" --tray"+(App.Portable?" --portable":"");
    private static bool StartupEnabled(){try{using var k=Registry.CurrentUser.OpenSubKey(RunKey);return string.Equals(k?.GetValue(RunValue) as string,StartupCommand(),StringComparison.OrdinalIgnoreCase);}catch{return false;}}
    private static void SetStartup(bool value)
    {
        using var k=Registry.CurrentUser.CreateSubKey(RunKey)??throw new InvalidOperationException("Windows başlangıç ayarı açılamadı.");
        if(value)k.SetValue(RunValue,StartupCommand());else if(string.Equals(k.GetValue(RunValue) as string,StartupCommand(),StringComparison.OrdinalIgnoreCase))k.DeleteValue(RunValue,false);
    }
    private void Safe(Action a){try{a();}catch(Exception ex){Ui.Error(this,ex);}}
    private void Save()=>Safe(()=>{
        if(!int.TryParse(volume.Text,out int v)||v<0||v>100)throw new ArgumentException("Ses seviyesi 0–100 olmalı.");
        if(!int.TryParse(repeat.Text,out int r)||r<0||r>240)throw new ArgumentException("Ses tekrar aralığı 0–240 dakika olmalı.");
        Ui.ParseTime(start.Text);Ui.ParseTime(end.Text);
        bool old=StartupEnabled();bool wanted=startup.IsChecked==true;
        object? previousValue=null;RegistryValueKind previousKind=RegistryValueKind.String;
        if(old!=wanted)
        {
            using(var key=Registry.CurrentUser.OpenSubKey(RunKey))
            {
                previousValue=key?.GetValue(RunValue,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(previousValue!=null)previousKind=key!.GetValueKind(RunValue);
            }
            SetStartup(wanted);
        }
        try{store.SetSettings(new Dictionary<string,string>{["auto_backup"]=autoBackup.IsChecked==true?"1":"0",["theme"]=Ui.Selected(theme),["sound_enabled"]=sound.IsChecked==true?"1":"0",["volume"]=v.ToString(),["sound_repeat"]=r.ToString(),["topmost"]=topmost.IsChecked==true?"1":"0",["quiet_enabled"]=quiet.IsChecked==true?"1":"0",["quiet_start"]=start.Text.Trim(),["quiet_end"]=end.Text.Trim(),["critical_override"]=critical.IsChecked==true?"1":"0"});}
        catch(Exception saveError)
        {
            if(old!=wanted)
            {
                try
                {
                    using var key=Registry.CurrentUser.CreateSubKey(RunKey)??throw new InvalidOperationException("Önceki başlangıç ayarı geri yüklenemedi.");
                    if(previousValue==null)key.DeleteValue(RunValue,false);else key.SetValue(RunValue,previousValue,previousKind);
                }
                catch(Exception restoreError){throw new AggregateException("Ayarlar kaydedilemedi ve Windows başlangıç tercihi geri yüklenemedi. Başlangıç tercihini yeniden kontrol et.",saveError,restoreError);}
            }
            throw;
        }
        App.ApplyTheme(Ui.Selected(theme));result.Text="Ayarlar kaydedildi.";Close();
    });
    private void RefreshBackupStatus()=>backupStatus.Text=store.LastSuccessfulBackupUtc is {} at
        ? "Son başarılı yedek: "+at.ToLocalTime().ToString("dd.MM.yyyy HH:mm",Ui.Tr)+" · Yedek yalnızca alındığı andaki veriyi içerir."
        : "Henüz başarılı yedek zamanı kaydedilmedi.";
    private async void DataOperation(string message,Func<CancellationToken,Task> action)
    {
        if(operationRunning)return;
        operationRunning=true;closeAfterOperation=false;operationStop=new CancellationTokenSource();
        ((UIElement)Content).IsEnabled=false;result.Text=message;
        try{await action(operationStop.Token);RefreshBackupStatus();}
        catch(OperationCanceledException){result.Text="İşlem iptal edildi.";}
        catch(Exception ex){Ui.Error(this,ex);result.Text="İşlem tamamlanamadı.";}
        finally
        {
            operationStop.Dispose();operationStop=null;operationRunning=false;((UIElement)Content).IsEnabled=true;
            if(closeAfterOperation)Close();
        }
    }
    private void Backup()=>Safe(()=>
    {
        var d=new SaveFileDialog{Title="Relios veri yedeği",Filter="Relios veritabanı (*.db)|*.db",FileName=$"Relios-Yedek-{DateTime.Now:yyyyMMdd-HHmmss}.db",OverwritePrompt=false};
        if(d.ShowDialog(this)!=true)return;EnsureNewFile(d.FileName);
        DataOperation("Yedek hazırlanıyor… Pencereyi kapatarak iptal edebilirsin.",async token=>
        {
            await store.BackupAsync(d.FileName,token);result.Text="Veri yedeği doğrulandı ve oluşturuldu.";
        });
    });
    private void RestoreBackup()=>Safe(()=>
    {
        var dialog=new RestoreWindow(store.DatabasePath){Owner=this};
        if(dialog.ShowDialog()==true && dialog.Prepared is {} prepared){RestoreRequest=prepared;Close();}
    });
    private void Export()=>Safe(()=>
    {
        var d=new SaveFileDialog{Filter="JSON (*.json)|*.json",FileName=$"Relios-Hatirlatmalar-{DateTime.Now:yyyyMMdd-HHmmss}.json",OverwritePrompt=false};
        if(d.ShowDialog(this)!=true)return;EnsureNewFile(d.FileName);
        DataOperation("Hatırlatmalar dışa aktarılıyor…",async token=>
        {
            await Task.Run(()=>WriteTextNew(d.FileName,store.ExportJson(),token),token);result.Text="Hatırlatmalar dışa aktarıldı.";
        });
    });
    private void Import()=>Safe(()=>
    {
        var d=new OpenFileDialog{Filter="JSON (*.json)|*.json",CheckFileExists=true};if(d.ShowDialog(this)!=true)return;
        if(new FileInfo(d.FileName).Length>32*1024*1024)throw new ArgumentException("Aktarım dosyası çok büyük.");
        DataOperation("Aktarım önizlemesi hazırlanıyor…",async token=>
        {
            string json;
            using(var stream=new FileStream(d.FileName,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                if(stream.Length>32*1024*1024)throw new ArgumentException("Aktarım dosyası çok büyük.");
                using var reader=new StreamReader(stream,Encoding.UTF8,true);
                json=await reader.ReadToEndAsync(token);
            }
            var preview=await Task.Run(()=>store.PreviewImport(json),token);token.ThrowIfCancellationRequested();
            var dialog=new ImportWindow(store,preview){Owner=this};
            if(dialog.ShowDialog()==true && dialog.Result is {} imported)
                result.Text=$"{imported.Added} kayıt duraklatılmış olarak eklendi. {imported.IdenticalSkipped} aynı kayıt ve {imported.ConflictsSkipped} farklı içerikli kayıt eklenmedi.";
            else result.Text="İçe aktarma iptal edildi; kayıtlar değiştirilmedi.";
        });
    });
    private static void WriteTextNew(string path,string text,CancellationToken token)
    {
        path=Path.GetFullPath(path);EnsureNewFile(path);
        string temporary=Path.Combine(Path.GetDirectoryName(path)!,".Relios-export-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using var writer=new StreamWriter(stream,new UTF8Encoding(false),4096,leaveOpen:true);
                for(int offset=0;offset<text.Length;offset+=4096){token.ThrowIfCancellationRequested();writer.Write(text.AsSpan(offset,Math.Min(4096,text.Length-offset)));}
                writer.Flush();stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();File.Move(temporary,path,false);
        }
        finally{try{File.Delete(temporary);}catch{}}
    }
    private static void EnsureNewFile(string path)
    {
        if(File.Exists(path))throw new IOException("Bu dosya zaten var. Üzerine yazmamak için farklı bir dosya adı seç.");
    }
    private void Reset()=>Safe(()=>{
        if(MessageBox.Show(this,"Görünüm, bildirim ve otomatik yedek ayarları varsayılana dönsün mü? Hatırlatmalar, notlar ve geçmiş korunur. Windows başlangıç tercihi değişmez.","Varsayılan ayarlar",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        store.ResetPreferences();App.ApplyTheme(store.Setting("theme","Graphite"));
        theme.SelectedItem=store.Setting("theme","Graphite");sound.IsChecked=store.Setting("sound_enabled","1")=="1";
        volume.Text=store.Setting("volume","65");repeat.Text=store.Setting("sound_repeat","0");
        topmost.IsChecked=store.Setting("topmost","1")=="1";quiet.IsChecked=store.Setting("quiet_enabled","0")=="1";
        start.Text=store.Setting("quiet_start","22:00");end.Text=store.Setting("quiet_end","08:00");
        critical.IsChecked=store.Setting("critical_override","0")=="1";autoBackup.IsChecked=store.Setting("auto_backup","1")=="1";
        result.Text="Varsayılan ayarlar uygulandı.";
    });
    private void Diagnostics()=>Safe(()=>{
        var dialog=new SaveFileDialog{Title="Tanılama raporu",Filter="Metin (*.txt)|*.txt",FileName=$"Relios-Tanilama-{DateTime.Now:yyyyMMdd-HHmmss}.txt",OverwritePrompt=false};
        if(dialog.ShowDialog(this)!=true)return;EnsureNewFile(dialog.FileName);
        DataOperation("Teknik rapor hazırlanıyor…",async token=>
        {
            await Task.Run(()=>WriteTextNew(dialog.FileName,store.DiagnosticReport(token),token),token);
            result.Text="Teknik rapor kaydedildi. Not ve hatırlatma metinleri rapora eklenmedi.";
        });
    });
    private void Integrity()=>DataOperation("Relios kayıtları doğrulanıyor…",async token=>
    {
        var status=await Task.Run(()=>store.CheckIntegrity(token),token);token.ThrowIfCancellationRequested();
        result.Text=status=="ok"?"Relios kayıtları doğrulandı.":"Kayıt doğrulama sonucu: "+status;
    });
}
