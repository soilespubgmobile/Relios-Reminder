using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Relios.Core;

namespace Relios.App;

internal sealed class SettingsWindow : Window
{
    private readonly Store store;
    private readonly ComboBox theme, alarmTone;
    private readonly CheckBox sound, topmost, quiet, critical, startup, autoBackup;
    private readonly TextBox volume, repeat, start, end;
    private readonly TextBlock result;
    private readonly TextBlock backupStatus;
    private readonly TextBlock toneDescription, previewStatus;
    private readonly Button previewButton;
    private readonly Func<IAlarmSoundPlayback> soundPlaybackFactory;
    private IAlarmSoundPlayback? previewPlayback;
    private bool previewPlaying, previewClosed;
    private bool operationRunning, closeAfterOperation;
    private CancellationTokenSource? operationStop;
    private object?[] savedFields;
    private readonly bool? savedStartup;
    private object?[] PreferenceFields() => [theme.SelectedItem,alarmTone.SelectedValue,volume.Text,repeat.Text,
        start.Text,end.Text,sound.IsChecked,topmost.IsChecked,quiet.IsChecked,critical.IsChecked,autoBackup.IsChecked];
    internal bool CanEndSession => IsEnabled && OwnedWindows.Count==0 && !operationRunning && RestoreRequest is null &&
        startup.IsChecked==savedStartup && savedFields.SequenceEqual(PreferenceFields());
    internal PreparedRestore? RestoreRequest { get; private set; }
    private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue="ReliosReminder";
    internal SettingsWindow(Store store, Func<IAlarmSoundPlayback>? soundPlaybackFactory = null)
    {
        this.store=store;
        this.soundPlaybackFactory=soundPlaybackFactory ?? (() => new AlarmSoundPlayback());
        Ui.Window(this,"Relios Reminder · Ayarlar",540,690);
        var p=Ui.Body("Ayarlar","Hatırlatmalar, notlar ve ayarlar bu bilgisayarda saklanır.");
        theme=Ui.Choice(new[]{"Graphite","Soft Slate","Midnight","Warm Paper","Sistem"},store.Setting("theme","Graphite"));
        Ui.Field(p,"Görünüm",theme);
        sound=Ui.Check("Sesli bildirimler",store.Setting("sound_enabled","1")=="1");p.Children.Add(sound);
        alarmTone=new ComboBox
        {
            Name="AlarmSoundChoice", Margin=new Thickness(0,0,0,8),
            ItemsSource=AlarmTones.All, DisplayMemberPath=nameof(AlarmTone.Name), SelectedValuePath=nameof(AlarmTone.Id)
        };
        alarmTone.SelectedValue=AlarmTones.ResolveId(store.Setting("alarm_sound",AlarmTones.DefaultId));
        Ui.Field(p,"Alarm sesi",alarmTone);
        toneDescription=Ui.Text(SelectedTone.Description,12,"Muted");
        toneDescription.Name="AlarmSoundDescription";
        p.Children.Add(toneDescription);
        volume=Ui.Input(store.Setting("volume",Preferences.Defaults["volume"]),3);
        volume.Name="AlarmVolume";
        Ui.Field(p,"Alarm ses seviyesi (0–100)",volume);
        previewButton=Ui.Button("Sesi dinle",TogglePreview);
        previewButton.Name="SoundPreviewButton";
        AutomationProperties.SetName(previewButton,"Seçilen alarm sesini dinle");
        var previewActions=new WrapPanel();
        previewActions.Children.Add(previewButton);
        p.Children.Add(previewActions);
        previewStatus=Ui.Text("",12,"Muted");
        previewStatus.Name="SoundPreviewStatus";
        previewStatus.Visibility=Visibility.Collapsed;
        p.Children.Add(previewStatus);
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
        var planning=new WrapPanel();
        planning.Children.Add(Ui.Button("Kategoriye ara ver",PauseCategory));
        planning.Children.Add(Ui.Button("Ajandayı TXT olarak aktar",ExportAgenda));
        p.Children.Add(planning);
        var data=new WrapPanel();data.Children.Add(Ui.Button("Tam veri yedeği",Backup));data.Children.Add(Ui.Button("Yedekten geri yükle",RestoreBackup));data.Children.Add(Ui.Button("JSON dışa aktar",Export));data.Children.Add(Ui.Button("JSON içe aktar",Import));data.Children.Add(Ui.Button("Kayıtları doğrula",Integrity));data.Children.Add(Ui.Button("Tanılama raporu",Diagnostics));p.Children.Add(data);
        p.Children.Add(Ui.Text("JSON aktarımı hatırlatma tanımlarını taşır; notlar, bekleyen alarmlar, ayarlar ve geçmiş tam veri yedeğinde bulunur. İçe aktarılan görevler yanlış alarm vermemesi için duraklatılır.",12,"Muted"));
        Content=Ui.Scroll(p);
        alarmTone.SelectionChanged+=(_,_)=>{toneDescription.Text=SelectedTone.Description;SoundSettingsChanged();};
        volume.TextChanged+=(_,_)=>SoundSettingsChanged();
        sound.Checked+=(_,_)=>SoundSettingsChanged();
        sound.Unchecked+=(_,_)=>SoundSettingsChanged();
        Closing+=(_,e)=>
        {
            StopPreview();
            if(!operationRunning)return;
            e.Cancel=true;closeAfterOperation=true;operationStop?.Cancel();
            result.Text="İşlemin güvenli biçimde durması bekleniyor…";
        };
        savedStartup=startup.IsChecked;
        savedFields=PreferenceFields();
        Closed+=(_,_)=>DisposePreview();
    }
    private AlarmTone SelectedTone=>alarmTone.SelectedItem as AlarmTone ?? AlarmTones.All.First(x=>x.Id==AlarmTones.DefaultId);
    private void SoundSettingsChanged()
    {
        bool wasPlaying=previewPlaying;
        StopPreview();
        PreviewMessage(wasPlaying?"Önizleme durduruldu.":"");
    }
    private void TogglePreview()
    {
        if(previewClosed)return;
        if(previewPlaying){StopPreview();PreviewMessage("Önizleme durduruldu.");return;}
        if(!int.TryParse(volume.Text,out int level)||level<0||level>100)
        {
            PreviewMessage("Ses seviyesi 0–100 olmalı.",true);
            return;
        }
        if(level==0)
        {
            StopPreview();
            PreviewMessage("Ses seviyesi 0; önizleme sessiz.");
            return;
        }
        try
        {
            // Preview is an explicit audition of the current unsaved choices.
            // It does not change preferences, alarms, history or OS volume.
            var tone=SelectedTone;
            string path=AlarmSound.EnsureAvailable(App.DataFolder,tone.Id);
            if(previewPlayback==null)
            {
                previewPlayback=soundPlaybackFactory() ?? throw new InvalidOperationException("Ses çalar oluşturulamadı.");
                previewPlayback.Failed+=PreviewFailed;
                previewPlayback.Ended+=PreviewEnded;
            }
            previewPlaying=true;
            UpdatePreviewButton();
            PreviewMessage(tone.Name+" · "+level+" / 100");
            previewPlayback.Play(path,level/100d);
        }
        catch(Exception ex)
        {
            StopPreview();App.Log(ex);
            PreviewMessage("Ses önizlemesi çalınamadı. Ses çıkışını kontrol et.",true);
        }
    }
    private void ExportAgenda()
    {
        try
        {
            var dialog=new SaveFileDialog{FileName="Relios-Ajanda-"+DateTime.Today.ToString("yyyy-MM-dd"),DefaultExt=".txt",Filter="Metin (*.txt)|*.txt"};
            if(dialog.ShowDialog(this)!=true)return;
            var text=store.AgendaText();
            var temp=Path.Combine(Path.GetDirectoryName(dialog.FileName)!,".Relios-"+Guid.NewGuid().ToString("N")+".tmp");
            try{File.WriteAllText(temp,text,new UTF8Encoding(true));File.Move(temp,dialog.FileName,true);}
            finally{if(File.Exists(temp))File.Delete(temp);}
            result.Text="Ajanda kaydedildi.";
        }catch(Exception ex){result.Text=ex.Message;}
    }

    private void PauseCategory()
    {
        var records=store.Load().Where(r=>!r.Deleted&&r.State==ReminderState.Active).ToList();
        var pauses=store.CategoryPauses();
        var names=records.Select(r=>r.Category).Concat(pauses.Select(p=>p.Category)).Distinct().OrderBy(c=>c).ToArray();
        if(names.Length==0){result.Text="Ara verilecek etkin kategori bulunamadı.";return;}
        var dialog=new Window{Owner=this};Ui.Window(dialog,"Kategoriye ara ver",490,480);
        var body=Ui.Body("Kategoriye ara ver","Seçtiğin dönüş gününde alarmlar yeniden başlar. Kaçan tek seferlik işler kalır; tekrarlı işler kendi düzenine döner.");
        var category=Ui.Choice(names,names[0]);Ui.Field(body,"Kategori",category);
        var date=Ui.Input("",10);Ui.Field(body,"Dönüş günü · GG.AA.YYYY",date);
        var preview=Ui.Text("");body.Children.Add(preview);
        void Describe()
        {
            var name=Ui.Selected(category);
            var active=pauses.FirstOrDefault(p=>p.Category==name);
            date.Text=(active?.Resume??DateTime.Today.AddDays(1)).ToString("dd.MM.yyyy");
            preview.Text=(active==null?"":"Ara verildi · ")+string.Join(", ",records.Where(r=>r.Category==name).Select(r=>r.Title));
        }
        category.SelectionChanged+=(_,_)=>Describe();Describe();
        body.Children.Add(Ui.Button("Dönüş gününü kaydet",()=>
        {
            try{store.PauseCategory(Ui.Selected(category),Ui.ParseDate(date.Text),DateTimeOffset.UtcNow,TimeZoneInfo.Local);dialog.DialogResult=true;}
            catch(Exception ex){preview.Text=ex.Message;}
        },true));body.Children.Add(Ui.Button("Vazgeç",dialog.Close));dialog.Content=Ui.Scroll(body);dialog.ShowDialog();
    }

    private void PreviewFailed(Exception ex)
    {
        if(!previewPlaying||previewClosed)return;
        StopPreview();App.Log(ex);
        PreviewMessage("Ses önizlemesi çalınamadı. Ses çıkışını kontrol et.",true);
    }
    private void PreviewEnded()
    {
        if(!previewPlaying||previewClosed)return;
        StopPreview();
        PreviewMessage("Önizleme tamamlandı.");
    }
    private void PreviewMessage(string message,bool isError=false)
    {
        previewStatus.Text=message;
        previewStatus.SetResourceReference(TextBlock.ForegroundProperty,isError?"Bad":"Muted");
        previewStatus.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
    }
    private void UpdatePreviewButton()
    {
        previewButton.Content=previewPlaying?"Durdur":"Sesi dinle";
        AutomationProperties.SetName(previewButton,previewPlaying?"Ses önizlemesini durdur":"Seçilen alarm sesini dinle");
    }
    private void StopPreview()
    {
        previewPlaying=false;UpdatePreviewButton();
        try{previewPlayback?.Stop();}catch(Exception ex){App.Log(ex);}
    }
    private void DisposePreview()
    {
        previewClosed=true;StopPreview();
        var previous=previewPlayback;previewPlayback=null;
        if(previous==null)return;
        previous.Failed-=PreviewFailed;previous.Ended-=PreviewEnded;
        try{previous.Dispose();}catch(Exception ex){App.Log(ex);}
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
        StopPreview();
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
        try{store.SetSettings(new Dictionary<string,string>{["auto_backup"]=autoBackup.IsChecked==true?"1":"0",["theme"]=Ui.Selected(theme),["sound_enabled"]=sound.IsChecked==true?"1":"0",["alarm_sound"]=SelectedTone.Id,["volume"]=v.ToString(),["sound_repeat"]=r.ToString(),["topmost"]=topmost.IsChecked==true?"1":"0",["quiet_enabled"]=quiet.IsChecked==true?"1":"0",["quiet_start"]=start.Text.Trim(),["quiet_end"]=end.Text.Trim(),["critical_override"]=critical.IsChecked==true?"1":"0"});}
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
        StopPreview();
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
            await Task.Run(()=>WriteNewFile(d.FileName,token,stream=>store.WriteJson(stream,token)),token);result.Text="Hatırlatmalar dışa aktarıldı.";
        });
    });
    private void Import()=>Safe(()=>
    {
        var d=new OpenFileDialog{Filter="JSON (*.json)|*.json",CheckFileExists=true};if(d.ShowDialog(this)!=true)return;
        DataOperation("Aktarım önizlemesi hazırlanıyor…",async token=>
        {
            var preview=await store.PreviewImportFileAsync(d.FileName,token);token.ThrowIfCancellationRequested();
            var dialog=new ImportWindow(store,preview){Owner=this};
            if(dialog.ShowDialog()==true && dialog.Result is {} imported)
                result.Text=$"{imported.Added} kayıt duraklatılmış olarak eklendi. {imported.IdenticalSkipped} aynı kayıt ve {imported.ConflictsSkipped} farklı içerikli kayıt eklenmedi.";
            else result.Text="İçe aktarma iptal edildi; kayıtlar değiştirilmedi.";
        });
    });
    private static void WriteTextNew(string path,string text,CancellationToken token)
    {
        WriteNewFile(path,token,stream=>
        {
            using var writer=new StreamWriter(stream,new UTF8Encoding(false),4096,leaveOpen:true);
            for(int offset=0;offset<text.Length;offset+=4096){token.ThrowIfCancellationRequested();writer.Write(text.AsSpan(offset,Math.Min(4096,text.Length-offset)));}
        });
    }
    private static void WriteNewFile(string path,CancellationToken token,Action<FileStream> write)
    {
        path=Path.GetFullPath(path);EnsureNewFile(path);
        string temporary=Path.Combine(Path.GetDirectoryName(path)!,".Relios-export-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                write(stream);
                stream.Flush(true);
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
        StopPreview();
        if(MessageBox.Show(this,"Görünüm, bildirim ve otomatik yedek ayarları varsayılana dönsün mü? Hatırlatmalar, notlar ve geçmiş korunur. Windows başlangıç tercihi değişmez.","Varsayılan ayarlar",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        store.ResetPreferences();App.ApplyTheme(store.Setting("theme","Graphite"));
        theme.SelectedItem=store.Setting("theme","Graphite");sound.IsChecked=store.Setting("sound_enabled","1")=="1";
        alarmTone.SelectedValue=AlarmTones.ResolveId(store.Setting("alarm_sound",AlarmTones.DefaultId));
        toneDescription.Text=SelectedTone.Description;
        volume.Text=store.Setting("volume",Preferences.Defaults["volume"]);repeat.Text=store.Setting("sound_repeat","0");
        topmost.IsChecked=store.Setting("topmost","1")=="1";quiet.IsChecked=store.Setting("quiet_enabled","0")=="1";
        start.Text=store.Setting("quiet_start","22:00");end.Text=store.Setting("quiet_end","08:00");
        critical.IsChecked=store.Setting("critical_override","0")=="1";autoBackup.IsChecked=store.Setting("auto_backup","1")=="1";
        savedFields=PreferenceFields();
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
