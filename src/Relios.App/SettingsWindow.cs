using System;
using System.Collections.Generic;
using System.IO;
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
        var data=new WrapPanel();data.Children.Add(Ui.Button("Tam veri yedeği",Backup));data.Children.Add(Ui.Button("JSON dışa aktar",Export));data.Children.Add(Ui.Button("JSON içe aktar",Import));data.Children.Add(Ui.Button("Kayıtları doğrula",Integrity));data.Children.Add(Ui.Button("Tanılama raporu",Diagnostics));p.Children.Add(data);
        p.Children.Add(Ui.Text("JSON aktarımı hatırlatma tanımlarını taşır; notlar, bekleyen alarmlar, ayarlar ve geçmiş tam veri yedeğinde bulunur. İçe aktarılan görevler yanlış alarm vermemesi için duraklatılır.",12,"Muted"));
        Content=Ui.Scroll(p);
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
    private void Backup()=>Safe(()=>{var d=new SaveFileDialog{Title="Relios veri yedeği",Filter="Relios veritabanı (*.db)|*.db",FileName=$"Relios-Yedek-{DateTime.Now:yyyyMMdd-HHmmss}.db",OverwritePrompt=false};if(d.ShowDialog(this)==true){EnsureNewFile(d.FileName);store.Backup(d.FileName);result.Text="Veri yedeği oluşturuldu.";}});
    private void Export()=>Safe(()=>{var d=new SaveFileDialog{Filter="JSON (*.json)|*.json",FileName=$"Relios-Hatirlatmalar-{DateTime.Now:yyyyMMdd-HHmmss}.json",OverwritePrompt=false};if(d.ShowDialog(this)==true){EnsureNewFile(d.FileName);using(var f=new FileStream(d.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))using(var w=new StreamWriter(f))w.Write(store.ExportJson());result.Text="Hatırlatmalar dışa aktarıldı.";}});
    private void Import()=>Safe(()=>{var d=new OpenFileDialog{Filter="JSON (*.json)|*.json",CheckFileExists=true};if(d.ShowDialog(this)!=true)return;if(new FileInfo(d.FileName).Length>32*1024*1024)throw new ArgumentException("Aktarım dosyası çok büyük.");int n=store.ImportJson(File.ReadAllText(d.FileName));result.Text=$"{n} hatırlatma duraklatılmış olarak eklendi.";});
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
        using(var stream=new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(stream))writer.Write(store.DiagnosticReport());
        result.Text="Teknik rapor kaydedildi. Not ve hatırlatma metinleri rapora eklenmedi.";
    });
    private void Integrity()=>Safe(()=>{var status=store.CheckIntegrity();result.Text=status=="ok"?"Relios kayıtları doğrulandı.":"Kayıt doğrulama sonucu: "+status;});
}
