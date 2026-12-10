using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Relios.Core;
using Forms=System.Windows.Forms;

namespace Relios.App;

public partial class MainWindow:Window
{
    private readonly Store store;
    private readonly bool servicesEnabled;
    private readonly AlarmWorker? worker;
    private readonly Forms.NotifyIcon? tray;
    private readonly System.Drawing.Icon? trayIcon;
    private readonly AlarmWindow alarm;
    private AlarmWindow? testAlarm;
    private NotesWindow? notesWindow;
    private Reminder? undoBefore, undoAfter;
    private ReminderSnapshot snapshot=new(new(),new());
    private bool ready,exiting,busy;
    private int refreshQueued;
    private int snapshotDirty=1;
    private string view="All";
    private DateTime lastDay=DateTime.Today;
    private DateTimeOffset lastRefresh=DateTimeOffset.MinValue;
    private readonly CultureInfo tr=CultureInfo.GetCultureInfo("tr-TR");
    private sealed record Row(Reminder Item,string Title,string Details,string When,string RepeatText,string Status,Brush StatusBrush,OccurrenceTarget? Target)
    {
        public DateTimeOffset? Next=>Target?.At;
    }
    private sealed record HistoryRow(string Title,string Action,string At);

    public MainWindow(Store s, bool enableServices = true, bool restored = false)
    {
        store=s;servicesEnabled=enableServices;InitializeComponent();
        alarm=new AlarmWindow(AlarmActionRequested,store.Setting,(items,now)=>{if(store.RecordShown(items,now)>0)Interlocked.Exchange(ref snapshotDirty,1);},openLinked:OpenLinked,undo:()=>{ShowMain();UndoClick(this,new RoutedEventArgs());},canUndo:()=>store.HasCompletionUndo);
        if(enableServices)
        {
        trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??(System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        tray=new Forms.NotifyIcon{Icon=trayIcon,Text="Relios Reminder",Visible=true};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Relios Reminder'ı aç",null,(_,_)=>Dispatcher.BeginInvoke(new Action(ShowMain)));
        menu.Items.Add("Yeni hatırlatma",null,(_,_)=>Dispatcher.BeginInvoke(new Action(()=>{ShowMain();Edit(null);})));
        menu.Items.Add("Not defteri",null,(_,_)=>Dispatcher.BeginInvoke(new Action(OpenNotes)));
        menu.Items.Add("Alarm merkezi",null,(_,_)=>Dispatcher.BeginInvoke(new Action(alarm.Reveal)));
        menu.Items.Add("Çıkış",null,(_,_)=>Dispatcher.BeginInvoke(new Action(()=>ExitApp(false))));
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Dispatcher.BeginInvoke(new Action(ShowMain));
        }
        if(restored)view="Paused";
        ready=true;Reload();SelectNav();
        if(restored)Subtitle.Text="Yedek geri yüklendi. Tarihleri gözden geçirerek istediğin hatırlatmayı etkinleştirebilirsin.";
        if(enableServices) worker=new AlarmWorker(store,Publish,WorkerError,maintenanceError:App.Log);
        SystemEvents.TimeChanged+=ClockChanged;SystemEvents.PowerModeChanged+=PowerChanged;
        Application.Current.SessionEnding+=SessionEnding;PreviewKeyDown+=Hotkey;
    }
    private Brush BrushFor(string key)=>(Brush)FindResource(key);
    private Reminder? Selected=>(TaskList.SelectedItem as Row)?.Item;
    internal void ShowMain(){if(exiting)return;Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();foreach(Window owned in OwnedWindows)if(owned.IsVisible){if(owned.WindowState==WindowState.Minimized)owned.WindowState=WindowState.Normal;owned.Activate();}}
    private void Hotkey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.N&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;Edit(null);}
        else if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;SearchBox.Focus();}
        else if(e.Key==Key.Z&&Keyboard.Modifiers==ModifierKeys.Control&&Keyboard.FocusedElement is not TextBoxBase&&(undoBefore!=null||store.HasCompletionUndo)){e.Handled=true;UndoClick(this,new RoutedEventArgs());}
    }
    private void ClockChanged(object? sender,EventArgs e){TimeZoneInfo.ClearCachedData();Interlocked.Exchange(ref snapshotDirty,1);worker?.Wake();}
    private void PowerChanged(object sender,PowerModeChangedEventArgs e){if(e.Mode==PowerModes.Resume){TimeZoneInfo.ClearCachedData();Interlocked.Exchange(ref snapshotDirty,1);worker?.Wake();}}
    private bool CanEndSession => !busy || OwnedWindows.OfType<SettingsWindow>().Any(window=>window.CanEndSession);
    private void SessionEnding(object sender,SessionEndingCancelEventArgs e){ExitApp(true);if(!exiting)e.Cancel=true;}
    private void WorkerError(Exception ex)
    {
        App.Log(ex);Dispatcher.BeginInvoke(new Action(()=>{if(exiting)return;HealthText.Text="Alarm motoru hata verdi; tekrar denenecek";HealthDot.Fill=BrushFor("Bad");}));
    }
    private void Publish(List<PendingAlarm> _,bool changed)
    {
        if(changed)Interlocked.Exchange(ref snapshotDirty,1);
        // At most one UI notification can be queued while the dispatcher is busy.
        if(Interlocked.Exchange(ref refreshQueued,1)!=0)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            Interlocked.Exchange(ref refreshQueued,0);if(exiting)return;
            try{
                // Read current state, not an old queued payload: an acknowledgement may have happened meanwhile.
                var now=DateTimeOffset.UtcNow;
                bool maintenanceIssue=worker?.MaintenanceIssue!=null&&store.Setting("auto_backup","1")=="1";
                HealthText.Text=maintenanceIssue?"Alarmlar aktif · yedekleme yeniden denenecek":"Alarm motoru aktif";
                HealthDot.Fill=BrushFor(maintenanceIssue?"Warn":"Good");
                HealthText.ToolTip=worker?.LastSuccessfulScanUtc is {} scan ? "Son başarılı alarm kontrolü: "+scan.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss",tr) : "Alarm kontrolü bekleniyor.";
                if(Interlocked.Exchange(ref snapshotDirty,0)==1||now-lastRefresh>=TimeSpan.FromSeconds(30)||now<lastRefresh||lastDay!=DateTime.Today){lastRefresh=now;lastDay=DateTime.Today;Reload();}
                alarm.Update(store.Ready(now));
            }catch(Exception ex){App.Log(ex);HealthText.Text="Bildirim hatası; tekrar denenecek";HealthDot.Fill=BrushFor("Bad");}
        }));
    }
    private void Reload(){snapshot=store.Snapshot();Refresh();}
    private void Refresh()
    {
        if(!ready||exiting)return;
        var selected=Selected?.Id;var now=DateTimeOffset.UtcNow;var zone=TimeZoneInfo.Local;
        var q=SearchBox.Text.Trim();SearchHint.Visibility=q.Length==0?Visibility.Visible:Visibility.Collapsed;
        var pending=snapshot.Pending.ToLookup(p=>p.ReminderId);
        var today=TimeZoneInfo.ConvertTime(now,zone).Date;
        var pausedCategories=store.CategoryPauses().ToDictionary(x=>x.Category,x=>x.Resume);
        var snoozedIds=snapshot.Pending.Where(p=>p.Snoozed&&p.AvailableAt>now).Select(p=>p.Id).ToHashSet();
        if(view=="History"){
            TaskList.Visibility=Visibility.Collapsed;HistoryList.Visibility=Visibility.Visible;TaskColumns.Visibility=Visibility.Collapsed;Actions.Visibility=Visibility.Collapsed;EmptyState.Visibility=Visibility.Collapsed;
            var h=store.History().Where(x=>q.Length==0||tr.CompareInfo.IndexOf(x.Title,q,CompareOptions.IgnoreCase)>=0).Select(x=>new HistoryRow(x.Title,x.Action,x.At.ToLocalTime().ToString("dd.MM.yyyy HH:mm",tr))).ToList();
            HistoryList.ItemsSource=h;CountText.Text=$"{h.Count} kayıt";
        }else{
            TaskList.Visibility=Visibility.Visible;HistoryList.Visibility=Visibility.Collapsed;TaskColumns.Visibility=Visibility.Visible;
            var all=snapshot.Reminders.Where(r=>view=="Trash"?r.Deleted:!r.Deleted).Select(r=>{
                var target=OccurrenceTarget.First(r,pending[r.Id],zone,view=="Today"?today:null);
                var next=target?.At;bool due=r.State==ReminderState.Active&&next.HasValue&&next.Value<=now;
                bool snoozed=target?.PendingId is long pendingId && snoozedIds.Contains(pendingId);
                bool todayTask=r.DayOnly && next?.LocalDateTime.Date==today && (!r.DayAlert || !due) && !snoozed;
                bool categoryPaused=pausedCategories.TryGetValue(r.Category,out var resume);
                string status=r.Deleted?"Silindi":r.State==ReminderState.Completed?"Tamamlandı":r.State==ReminderState.Paused?"Duraklatıldı":categoryPaused?"Ara · "+resume.ToString("dd.MM"):todayTask?"Bugün":due?"Gecikti":snoozed?"Ertelendi":r.DayOnly?"Günlük iş":"Bekliyor";
                string color=r.Deleted||r.State==ReminderState.Paused||categoryPaused?"Muted":r.State==ReminderState.Completed?"Good":due&&!todayTask?"Bad":snoozed?"Warn":"Accent";
                return new Row(r,r.Title,r.Category+" · "+r.Priority+(r.Notes.Length>0?" · "+r.Notes.Replace('\n',' '):""),(next??Schedule.ToUtc(r.Due,zone)).ToLocalTime().ToString(r.DayOnly&&!r.DayAlert?"dd.MM.yyyy":"dd.MM.yyyy HH:mm",tr),Schedule.RepeatLabel(r),status,BrushFor(color),target);
            });
            IEnumerable<Row> filtered=view switch{
                "Today"=>all.Where(x=>x.Item.State==ReminderState.Active&&x.Target!=null),
                "Upcoming"=>all.Where(x=>x.Item.State==ReminderState.Active&&x.Next.HasValue&&x.Next.Value>now),
                "Overdue"=>all.Where(x=>x.Item.State==ReminderState.Active&&x.Next.HasValue&&x.Next.Value<=now&&(!x.Item.DayOnly||x.Item.DayAlert||x.Next.Value.LocalDateTime.Date<DateTime.Today)),
                "Paused"=>all.Where(x=>x.Item.State==ReminderState.Paused),"Done"=>all.Where(x=>x.Item.State==ReminderState.Completed),"All"=>all.Where(x=>x.Item.State!=ReminderState.Completed),_=>all};
            if(q.Length>0)filtered=filtered.Where(x=>tr.CompareInfo.IndexOf(x.Title+" "+x.Details,q,CompareOptions.IgnoreCase)>=0);
            var rows=filtered.OrderByDescending(x=>x.Item.Pinned).ThenBy(x=>x.Item.State==ReminderState.Active?0:1).ThenBy(x=>x.Next??DateTimeOffset.MaxValue).ToList();
            TaskList.ItemsSource=rows;if(selected.HasValue)TaskList.SelectedItem=rows.FirstOrDefault(x=>x.Item.Id==selected);
            CountText.Text=$"{rows.Count} hatırlatma";EmptyState.Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
        }
        var nextDue=snapshot.Reminders.Where(r=>!r.Deleted&&r.State==ReminderState.Active&&(!r.DayOnly||r.DayAlert)&&!pausedCategories.ContainsKey(r.Category)).Select(r=>OccurrenceTarget.First(r,pending[r.Id],zone)?.At).Where(n=>n.HasValue).OrderBy(n=>n).FirstOrDefault();
        NextText.Text=nextDue==null?"Planlanmış alarm yok":"Sıradaki: "+nextDue.Value.ToLocalTime().ToString("dd.MM HH:mm",tr);SelectionChanged(this,null!);
    }
    private void SelectNav()
    {
        foreach(var b in new[]{NavAll,NavToday,NavUpcoming,NavOverdue,NavPaused,NavDone,NavHistory,NavTrash})NavigationState.SetIsActive(b,(string)b.Tag==view);
        PageTitle.Text=view switch{"Today"=>"Bugün","Upcoming"=>"Yaklaşan","Overdue"=>"Gecikenler","Paused"=>"Duraklatılanlar","Done"=>"Tamamlananlar","History"=>"İşlem geçmişi","Trash"=>"Çöp kutusu",_=>"Hatırlatmalar"};
        Subtitle.Text=view=="History"?"Son 1.000 işlem gösterilir.":view=="Trash"?"Silinen hatırlatmaları geri yükleyebilirsin.":"Hatırlatmaların bu bilgisayarda, çevrimdışı.";
    }
    internal void RefreshTheme(){SelectNav();Reload();}
    private void Navigate(object sender,RoutedEventArgs e)=>Guard(()=>{view=(string)((Button)sender).Tag;SelectNav();Refresh();});
    private void SearchChanged(object sender,TextChangedEventArgs e){if(ready)Guard(Refresh);}
    private void SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!ready)return;UndoButton.IsEnabled=undoBefore!=null||store.HasCompletionUndo;var r=Selected;bool trash=view=="Trash";
        Actions.Visibility=view!="History"&&(r!=null||undoBefore!=null||store.HasCompletionUndo)?Visibility.Visible:Visibility.Collapsed;
        EditButton.Visibility=DuplicateButton.Visibility=DoneButton.Visibility=PauseButton.Visibility=DeleteButton.Visibility=trash?Visibility.Collapsed:Visibility.Visible;RestoreButton.Visibility=PurgeButton.Visibility=trash?Visibility.Visible:Visibility.Collapsed;
        EditButton.IsEnabled=DuplicateButton.IsEnabled=DeleteButton.IsEnabled=RestoreButton.IsEnabled=PurgeButton.IsEnabled=r!=null;
        MoveButton.Visibility=!trash && r is {State:ReminderState.Active} && TaskList.SelectedItem is Row {Target:not null}?Visibility.Visible:Visibility.Collapsed;
        LinkedButton.Visibility=!trash && r?.LinkedNote!=null?Visibility.Visible:Visibility.Collapsed;
        DoneButton.IsEnabled=r?.State==ReminderState.Active;PauseButton.IsEnabled=r!=null&&r.State!=ReminderState.Completed;PauseButton.Content=r?.State==ReminderState.Paused?"Etkinleştir":"Duraklat";
    }
    private void NewClick(object sender,RoutedEventArgs e)=>Edit(null);
    private void EditClick(object sender,RoutedEventArgs e){if(Selected is {} r)Edit(r);}
    private void DuplicateClick(object sender,RoutedEventArgs e)
    {
        if(Selected is {} r && !r.Deleted)
            Edit(null,r with{Id=0,Due=r.Anchor,SnoozeUntil=null,State=ReminderState.Active,Deleted=false,Scheduled=true},true);
    }
    private void EditDoubleClick(object sender,MouseButtonEventArgs e){if(view!="Trash"&&Selected is {} r)Edit(r);}
    private void Edit(Reminder? item, Reminder? template = null, bool duplicate = false)
    {
        if(busy||exiting)return;busy=true;
        try{var dlg=new EditorWindow(item,(r,reset)=>{store.Save(r,item==null?"Oluşturuldu":"Düzenlendi",item,reset);ClearUndo();view="All";SelectNav();Reload();worker?.Wake();return true;},template,duplicate,store.NoteChoices()){Owner=this};dlg.ShowDialog();}
        catch(Exception ex){ShowError(ex);}finally{busy=false;}
    }
    private void DoneClick(object sender,RoutedEventArgs e)=>Mutate(r=>{store.Finish(r.Id,false,DateTimeOffset.UtcNow,TimeZoneInfo.Local,((Row)TaskList.SelectedItem).Target);undoBefore=null;undoAfter=null;});
    private void PauseClick(object sender,RoutedEventArgs e)=>Mutate(r=>TrackStateChange(r,r.State==ReminderState.Paused?ReminderState.Active:ReminderState.Paused));
    private void DeleteClick(object sender,RoutedEventArgs e)=>Mutate(r=>TrackStateChange(r,r.State,true));
    private void RestoreClick(object sender,RoutedEventArgs e)=>Mutate(r=>TrackStateChange(r,r.State,false));
    private void PurgeClick(object sender,RoutedEventArgs e){if(Selected is {} r&&MessageBox.Show(this,"Bu hatırlatma kalıcı olarak silinsin mi?","Kalıcı sil",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)Mutate(x=>{store.Purge(x.Id);ClearUndo();});}
    private void ClearUndo(){store.ForgetCompletion();undoBefore=null;undoAfter=null;UndoButton.IsEnabled=false;}
    private void TrackStateChange(Reminder reminder,ReminderState state,bool? deleted=null)
    {
        var change=store.ChangeState(reminder.Id,state,deleted,expected:reminder);
        store.ForgetCompletion();undoBefore=change.Before;undoAfter=change.After;UndoButton.IsEnabled=true;
    }
    private void UndoClick(object sender,RoutedEventArgs e)=>Guard(()=>{
        if(store.HasCompletionUndo){store.UndoCompletion();Reload();worker?.Wake();return;}
        if(undoBefore==null||undoAfter==null)return;
        store.UndoState(undoBefore,undoAfter);ClearUndo();Reload();worker?.Wake();
    });
    private void NotesClick(object sender,RoutedEventArgs e)=>OpenNotes();
    private void OpenNotes()=>Guard(()=>{
        if(exiting)return;
        if(notesWindow==null){notesWindow=new NotesWindow(store,CreateFromNote);notesWindow.Closed+=(_,_)=>notesWindow=null;}
        notesWindow.Show();if(notesWindow.WindowState==WindowState.Minimized)notesWindow.WindowState=WindowState.Normal;notesWindow.Activate();
    });
    private void CreateFromNote(Note note)
    {
        var content=note.Content;
        if(content.Length>12000)
        {
            if(MessageBox.Show(notesWindow!,"Bu not uzun. Hatırlatmaya ilk 12.000 karakter kopyalansın mı? Not defterindeki tam metin korunur.","Nottan hatırlatma",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            content=content[..12000];
        }
        ShowMain();Edit(null,new Reminder{Title=note.Title,Notes=content,LinkedNote=note.Id,Anchor=DateTime.Now.AddMinutes(10)});
    }
    private void Mutate(Action<Reminder> a){if(!busy&&Selected is {} r)Guard(()=>{a(r);Reload();worker?.Wake();});}
    private void Guard(Action a){try{a();}catch(Exception ex){ShowError(ex);}}
    private void ShowError(Exception ex){App.Log(ex);MessageBox.Show(this,"İşlem tamamlanamadı.\n\n"+ex.Message,"Relios Reminder",MessageBoxButton.OK,MessageBoxImage.Error);}
    private bool AlarmActionRequested(PendingAlarm p,AlarmAction a,DateTimeOffset? until)
    {
        try
        {
            store.Act(p.Id,a,DateTimeOffset.UtcNow,until,expected:p,requireReady:true);
            undoBefore=null;undoAfter=null;Reload();
            return true;
        }
        finally { worker?.Wake(); }
    }
    private void TestClick(object sender,RoutedEventArgs e)=>Guard(()=>OpenTestAlarm());
    internal void OpenTestAlarm(Func<IAlarmSoundPlayback>? soundPlaybackFactory = null)
    {
        testAlarm ??= new AlarmWindow((_,_,_) =>
        {
            Dispatcher.BeginInvoke(new Action(() => { testAlarm?.CloseForExit(); testAlarm = null; }));
            return true;
        }, store.Setting, soundPlaybackFactory: soundPlaybackFactory);
        testAlarm.ShowTestAlarm();
    }
    private async void SettingsClick(object sender,RoutedEventArgs e)
    {
        if(busy||exiting)return;busy=true;
        try
        {
            var settings=new SettingsWindow(store){Owner=this};settings.ShowDialog();
            if(exiting)return;
            if(settings.RestoreRequest is {} prepared)
            {
                using(prepared)await RestoreDatabase(prepared);
                return;
            }
            RefreshTheme();worker?.Wake();
        }
        catch(Exception ex){ShowError(ex);}finally{busy=false;}
    }
    internal async Task RestoreDatabase(PreparedRestore prepared, bool showResult = true)
    {
        if(notesWindow!=null&&!notesWindow.TrySavePending()){notesWindow.Show();notesWindow.Activate();return;}
        var path=store.DatabasePath;
        using var cancellation=new CancellationTokenSource();
        var progress=new Window();Ui.Window(progress,"Relios Reminder · Geri yükleniyor",470,260);
        progress.ResizeMode=ResizeMode.NoResize;
        var body=Ui.Body("Veriler geri yükleniyor","İşlem tamamlandığında program yeniden açılacak. Mevcut verinin ayrı yedeği korunur.");
        var status=Ui.Text("Hazırlanıyor…",13,"Muted");body.Children.Add(status);
        var cancel=Ui.Button("İptal",()=>{cancellation.Cancel();status.Text="İşlemin güvenli biçimde durması bekleniyor…";});body.Children.Add(cancel);
        progress.Content=Ui.Scroll(body);bool mayClose=false;
        progress.Closing+=(_,e)=>{if(!mayClose){e.Cancel=true;cancellation.Cancel();status.Text="İşlemin güvenli biçimde durması bekleniyor…";}};
        Exception? failure=null;bool restored=false;
        progress.Show();
        try
        {
            // Close all user windows/worker handles before touching the active database.
            CloseResources();store.Dispose();Hide();
            status.Text="Yedek doğrulanıyor ve uygulanıyor…";
            try
            {
                await Task.Run(()=>Recovery.Apply(prepared,path,cancellation.Token));
                restored=true;
            }
            catch(Exception ex)
            {
                failure=ex;
                var recovered=await Task.Run(()=>Recovery.RecoverInterrupted(path));
                restored=recovered.Outcome==RestoreRecoveryOutcome.Restored;
            }
            Store? replacementStore=null;
            try
            {
                replacementStore=new Store(path);
                App.ApplyTheme(replacementStore.Setting("theme","Graphite"));
                var replacement=new MainWindow(replacementStore,servicesEnabled,restored);
                Application.Current.MainWindow=replacement;replacement.Show();
                replacementStore=null; // The new main window owns this Store now.
                mayClose=true;progress.Close();Close();
                if(!showResult && failure!=null && !restored)throw new InvalidOperationException("Geri yükleme uygulanamadı.",failure);
                if(showResult && restored)
                    MessageBox.Show(replacement,"Yedek geri yüklendi. Hatırlatmalar duraklatılmış durumda; tarihlerini gözden geçirerek istediğini etkinleştirebilirsin. Önceki verinin yedeği de korundu.","Geri yükleme tamamlandı",MessageBoxButton.OK,MessageBoxImage.Information);
                else if(showResult && failure is OperationCanceledException)
                    MessageBox.Show(replacement,"Geri yükleme iptal edildi. İşlem öncesindeki verilerinle devam ediliyor.","Geri yükleme iptal edildi",MessageBoxButton.OK,MessageBoxImage.Information);
                else if(showResult && failure!=null)
                {
                    App.Log(failure);
                    MessageBox.Show(replacement,"Geri yükleme tamamlanamadı. İşlem öncesindeki verilerinle devam ediliyor.\n\n"+failure.Message,"Geri yükleme tamamlanamadı",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            }
            finally{replacementStore?.Dispose();}
        }
        catch(Exception ex)
        {
            if(!showResult)throw;
            App.Log(ex);
            MessageBox.Show(progress,"Program verileri açılamadı. Mevcut dosyalar ve geri dönüş yedeği korundu; programı yeniden açtığında geri yükleme durumu denetlenecek.\n\n"+ex.Message,"Geri yükleme durumu",MessageBoxButton.OK,MessageBoxImage.Error);
            Application.Current.Shutdown(1);
        }
        finally{mayClose=true;if(progress.IsVisible)progress.Close();}
    }
    private void OnClosing(object? sender,CancelEventArgs e){if(exiting)return;e.Cancel=true;Hide();}
    private void ExitApp(bool sessionEnding)
    {
        if(!sessionEnding && (busy || MessageBox.Show("Çıkış yaparsan program yeniden açılana kadar alarm veremez. Çıkılsın mı?","Relios Reminder",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes))return;
        if(TryPrepareExit())Application.Current.Shutdown();
    }
    internal bool TryPrepareExit()
    {
        if(exiting)return true;
        if(!CanEndSession)return false;
        if(notesWindow!=null&&!notesWindow.TrySavePending()){notesWindow.Show();notesWindow.Activate();return false;}
        CloseResources();store.Dispose();return true;
    }
    private void CloseResources()
    {
        if(exiting)return;
        exiting=true;SystemEvents.TimeChanged-=ClockChanged;SystemEvents.PowerModeChanged-=PowerChanged;Application.Current.SessionEnding-=SessionEnding;
        worker?.Dispose();notesWindow?.Close();alarm.CloseForExit();testAlarm?.CloseForExit();
        if(tray!=null){tray.Visible=false;tray.ContextMenuStrip?.Dispose();tray.Dispose();}trayIcon?.Dispose();
    }
    internal void CloseForSmoke(bool disposeStore = false)
    {
        CloseResources();if(disposeStore)store.Dispose();Close();
    }
}
