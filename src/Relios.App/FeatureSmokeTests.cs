using Relios.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Relios.App;

/// <summary>Real WPF actions against isolated fixtures, including a second-process activation probe.</summary>
internal static class FeatureSmokeTests
{
    internal static void Run(Action<string, bool> check, string dataDirectory, string reportDirectory)
    {
        string folder = Path.Combine(dataDirectory, "features-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        using var store = new Store(Path.Combine(folder, "features.db"));
        store.SetSettings(new Dictionary<string, string> { ["sound_enabled"] = "0", ["auto_backup"] = "0", ["topmost"] = "0" });
        MainWindow? main = null; NotesWindow? notes = null;
        try
        {
            var anchor = new DateTime(DateTime.Today.Year + 1, 1, 31, 9, 15, 37);
            var original = new Reminder
            {
                Title = "Aylık kopya örneği", Notes = "Özgün açıklama\nİkinci satır ığüşöç", Category = "İş",
                Priority = "Yüksek", Anchor = anchor, Due = anchor, Repeat = RepeatKind.Monthly,
                Sound = false, Pinned = true, EndDate = anchor.AddYears(1).Date
            };
            long originalId = store.Save(original, "Özgün kayıt");
            var when = Schedule.ToUtc(anchor, TimeZoneInfo.Local);
            store.GenerateDue(when, TimeZoneInfo.Local);
            var pending = store.Ready(when).Single();
            store.Act(pending.Id, AlarmAction.Snooze, when, when.AddMinutes(30));
            var before = store.Snapshot(); var historyBefore = store.History();
            main = new MainWindow(store, enableServices: false);
            ShowAndLayout(main);
            var list = (ListBox)main.FindName("TaskList"); list.SelectedIndex = 0;
            var duplicate = (Button)main.FindName("DuplicateButton");
            check("Duplicate action is enabled for a selected reminder", duplicate.IsEnabled);

            OpenDuplicate(duplicate, editor =>
            {
                check("Duplicate opens an unsaved draft with its original calendar anchor",
                    store.Load().Count == before.Reminders.Count &&
                    Input(editor, "Hatırlatma başlığı").Text == original.Title &&
                    Input(editor, "Tarih · GG.AA.YYYY").Text == anchor.ToString("dd.MM.yyyy") &&
                    Input(editor, "Hatırlatma notu").Text == original.Notes);
                Click(editor, "İptal");
            });
            check("Cancelling a duplicate leaves reminders, pending alarms and history unchanged",
                store.Snapshot().Reminders.SequenceEqual(before.Reminders) && store.Snapshot().Pending.SequenceEqual(before.Pending) && store.History().SequenceEqual(historyBefore));

            list.SelectedIndex = 0;
            OpenDuplicate(duplicate, editor => Click(editor, "Kaydet"));
            var copy = store.Load().Single(x => x.Id != originalId);
            check("Saving a duplicate creates a new identity and preserves precise recurrence and content",
                copy.Id > 0 && copy.Id != originalId && copy.Title == original.Title && copy.Notes == original.Notes &&
                copy.Category == original.Category && copy.Priority == original.Priority && copy.Anchor == anchor &&
                copy.Due == anchor && copy.Repeat == original.Repeat && copy.EndDate == original.EndDate &&
                copy.Pinned && !copy.Sound && copy.State == ReminderState.Active && copy.SnoozeUntil is null);
            check("Duplicating does not copy pending alarms or old operation history",
                store.Get(originalId) == before.Reminders.Single() && store.Snapshot().Pending.SequenceEqual(before.Pending) &&
                store.History().Count == historyBefore.Count + 1 && store.History().Count(x => x.Action == "Oluşturuldu") == historyBefore.Count(x => x.Action == "Oluşturuldu") + 1);

            int leapYear = DateTime.Today.Year + 1; while (!DateTime.IsLeapYear(leapYear)) leapYear++;
            var leap = new DateTime(leapYear, 2, 29, 10, 20, 41);
            Reminder? leapCopy = null;
            var leapEditor = new EditorWindow(null, (record, _) => { leapCopy = record; return true; },
                new Reminder { Title = "Artık yıl örneği", Anchor = leap, Due = leap, Repeat = RepeatKind.Yearly, Sound = false }, duplicate: true) { Owner = main };
            Modal(leapEditor, () => Click(leapEditor, "Kaydet"));
            check("Duplicate draft preserves a leap-day yearly anchor and hidden seconds", leapCopy?.Anchor == leap && leapCopy.Repeat == RepeatKind.Yearly);

            Reminder? planned=null;
            var linked=store.SaveNote(new Note{Title="Deneme servis notu"});
            var planEditor=new EditorWindow(null,(record,_)=>{planned=record;return true;},
                new Reminder{Anchor=anchor,Due=anchor,Title="Bakım",Repeat=RepeatKind.Monthly},noteChoices:store.NoteChoices()){Owner=main};
            Modal(planEditor,()=>
            {
                Descendants<CheckBox>(planEditor).Single(c=>Equals(c.Content,"Gün içinde yapılacak iş")).IsChecked=true;
                Descendants<CheckBox>(planEditor).Single(c=>Equals(c.Content,"Bitmediyse seçili saatte hatırlat")).IsChecked=true;
                Descendants<CheckBox>(planEditor).Single(c=>Equals(c.Content,"Tekrarı tamamladığım tarihten say")).IsChecked=true;
                Input(planEditor,"Ön uyarılar · kaç gün önce? (örn. 30, 7, 1)").Text="7, 1";
                Descendants<ComboBox>(planEditor).Single(c=>AutomationProperties.GetName(c)=="Bağlı not").SelectedValue=linked.Id;
                Click(planEditor,"Kaydet");
            });
            check("Planning editor saves relative cadence, day task, evening, multiple leads and linked note",planned is {AfterCompletion:true,DayOnly:true,DayAlert:true,LeadDays:"1,7"} && planned.LinkedNote==linked.Id);
            var planId=store.Save(planned!);main.RefreshTheme();
            var planRow=list.Items.Cast<object>().Single(row=>(string?)row.GetType().GetProperty("Title")?.GetValue(row)=="Bakım");
            list.SelectedItem=planRow;
            var move=(Button)main.FindName("MoveButton");
            var target=anchor.AddDays(-1);
            Exception? moveError=null;
            Application.Current.Dispatcher.BeginInvoke(new Action(()=>
            {
                var window=Application.Current.Windows.Cast<Window>().Single(x=>x.Title=="Yalnız bu tarihi taşı");
                try{Input(window,"Yeni tarih").Text=target.ToString("dd.MM.yyyy");Click(window,"Bu tarihi taşı");}
                catch(Exception ex){moveError=ex;}
                finally{if(window.IsVisible)window.Close();}
            }),DispatcherPriority.ApplicationIdle);
            move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(moveError!=null)throw moveError;
            check("Main list move command changes one occurrence without changing the recurrence rule",
                store.Snapshot().Pending.Any(p=>p.ReminderId==planId && p.Moved && p.AvailableAt.LocalDateTime.Date==target.Date));
            var linkButton=(Button)main.FindName("LinkedButton");
            linkButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            var openedNote=Application.Current.Windows.OfType<NotesWindow>().Single();
            check("Linked note action opens the saved note in the real editor",Descendants<TextBox>(openedNote).Any(box=>box.Text==linked.Title));
            openedNote.Close();store.ChangeState(planId,ReminderState.Paused,true);store.Purge(planId);
            store.DeleteNote(store.SaveNote(linked with{Deleted=true}));

            var incoming = original with { Notes = "Aktarımda gelen farklı açıklama\nTam metin korunur.", Category = "Kişisel" };
            var newItem = original with { Title = "Aktarılan yeni kayıt", Pinned = false };
            string json = JsonSerializer.Serialize(new Store.ExportFile(2, new List<Reminder> { incoming, newItem }));
            var import = new ImportWindow(store, store.PreviewImport(json)) { Owner = main };
            Modal(import, () =>
            {
                var selection = Descendants<CheckBox>(import).Single();
                var details = Descendants<TextBox>(import).Select(x => x.Text).ToArray();
                check("Import preview renders both conflicting contents and defaults to preserving existing records",
                    selection.IsChecked == false && details.Any(x => x.Contains(original.Notes, StringComparison.Ordinal)) &&
                    details.Any(x => x.Contains(incoming.Notes, StringComparison.Ordinal)));
                double width=import.Width,height=import.Height;
                import.Width=import.MinWidth;import.Height=import.MinHeight;import.UpdateLayout();
                var surface=(FrameworkElement)import.Content;
                var apply=Descendants<Button>(import).Single(x=>Equals(x.Content,"İçe aktar"));
                var bounds=apply.TransformToAncestor(surface).TransformBounds(new Rect(apply.RenderSize));
                check("Import actions remain inside the usable area at minimum window size",
                    apply.ActualHeight>=24 && bounds.Left>=0 && bounds.Top>=0 &&
                    bounds.Right<=surface.ActualWidth+1 && bounds.Bottom<=surface.ActualHeight+1);
                import.Width=width;import.Height=height;import.UpdateLayout();
                AppearanceSmokeTests.CheckWindowTheme(check,import,"Import preview Graphite");
                Capture(import, Path.Combine(reportDirectory, "import-preview.png"));
                Click(import, "İçe aktar");
            });
            check("Import preview default action adds only new records and reports skipped content",
                import.Result == new ImportResult(1, 0, 1) && store.Get(originalId)!.Notes == original.Notes &&
                store.Load().Single(x => x.Title == newItem.Title).State == ReminderState.Paused);

            var explicitImport = new ImportWindow(store, store.PreviewImport(json)) { Owner = main };
            Modal(explicitImport, () =>
            {
                Descendants<CheckBox>(explicitImport).Single().IsChecked = true;
                Click(explicitImport, "İçe aktar");
            });
            check("Explicit import choice adds a separate paused definition without replacing existing content",
                explicitImport.Result == new ImportResult(1, 1, 0) && store.Get(originalId)!.Notes == original.Notes &&
                store.Load().Single(x => x.Notes == incoming.Notes).State == ReminderState.Paused &&
                store.Snapshot().Pending.SequenceEqual(before.Pending));

            var note = store.SaveNote(new Note { Title = "Aktarım için not", Content = "Önceki metin" });
            notes = new NotesWindow(store, _ => { }) { Owner = main };
            ShowAndLayout(notes);
            Descendants<TextBox>(notes).Single(x => x.MaxLength == Note.MaxContentLength).Text = "Dışa aktarmadan önce kaydedilecek metin";
            var bulk = Descendants<Button>(notes).Single(x => Equals(x.Content, "Tüm notları dışa aktar"));
            check("Notebook exposes the bulk plain-text export action", bulk.IsEnabled && bulk.IsVisible);
            Exception? scopeFailure = null;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                var scope = Application.Current.Windows.Cast<Window>().SingleOrDefault(x => x.Title == "Notları dışa aktar · Relios Reminder");
                try
                {
                    if (scope is null) throw new InvalidOperationException("Toplu aktarım penceresi açılmadı.");
                    scope.UpdateLayout();
                    var choices = Descendants<CheckBox>(scope).ToArray();
                    check("Bulk export saves the current note and defaults to archive included, trash excluded",
                        choices.Length == 2 && choices[0].IsChecked == true && choices[1].IsChecked == false &&
                        store.GetNote(note.Id)!.Content == "Dışa aktarmadan önce kaydedilecek metin");
                    Click(scope, "Vazgeç");
                }
                catch (Exception ex) { scopeFailure = ex; }
                finally { if (scope?.IsVisible == true) scope.Close(); }
            }), DispatcherPriority.ApplicationIdle);
            bulk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (scopeFailure is not null) throw scopeFailure;
            notes.Close(); notes = null;

            string activationId = Guid.NewGuid().ToString("N");
            using var activated = new ManualResetEventSlim();
            using var primary = new LocalInstance(@"Local\ReliosSmoke_" + activationId, () => Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                main.ShowMain(); activated.Set();
            })));
            check("Isolated activation owner acquires one primary instance", primary.IsPrimary);
            main.WindowState = WindowState.Minimized; main.Hide(); Pump();
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--activation-probe"); start.ArgumentList.Add(activationId);
            using (var child = Process.Start(start) ?? throw new InvalidOperationException("İkinci süreç sınaması başlatılamadı."))
            {
                try
                {
                    WaitUntil(() => child.HasExited && activated.IsSet, TimeSpan.FromSeconds(12));
                    check("Second process activates the existing window without becoming another primary", child.ExitCode == 0 && activated.IsSet);
                    check("Activation restores a hidden and minimized main window", main.IsVisible && main.WindowState == WindowState.Normal);
                }
                finally { if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(3000); } }
            }
            check("Feature fixture remains internally consistent", store.CheckIntegrity() == "ok");
        }
        finally
        {
            notes?.Close(); main?.CloseForSmoke();
        }
        TestImportPlanningDifferences(check,folder);
        TestSessionEndWithSettings(check,folder);
        TestDisplayedOccurrences(check,folder);
        TestStaleCard(check, folder);
        TestUntimedEditor(check, folder);
        TestOccurrenceStatus(check, folder);
        RestoreScenarios(check, folder, reportDirectory);
    }

    private static void TestImportPlanningDifferences(Action<string,bool> check,string folder)
    {
        using var store=new Store(Path.Combine(folder,"planning-import.db"));
        var day=DateTime.Today.AddDays(3);
        var original=new Reminder{Title="Plan",Anchor=day,Due=day,Repeat=RepeatKind.Daily};
        var id=store.Save(original);
        foreach(var (row,label,expected) in new[]{
            (original with{AfterCompletion=true},"Tekrar başlangıcı","Tamamladığım tarih"),
            (original with{LeadDays="1,7"},"Ön uyarılar (gün önce)","1,7"),
            (original with{DayOnly=true},"Gün içinde yapılacak iş","Evet"),
            (original with{DayOnly=true,DayAlert=true},"Bitmediyse seçili saatte hatırlat","Evet")})
        {
            if(row.DayAlert)store.Save(original with{Id=id,DayOnly=true});
            string json=JsonSerializer.Serialize(new Store.ExportFile(3,new List<Reminder>{row}));
            var preview=store.PreviewImport(json);
            var window=new ImportWindow(store,preview);
            Modal(window,()=>
            {
                var details=Descendants<TextBox>(window).Where(b=>b.IsReadOnly && b.AcceptsReturn).Select(b=>b.Text).ToArray();
                check("Import conflict explains the differing field "+label,preview.ConflictCount==1 &&
                    details.Length==2 && details.Count(value=>value.Contains(label+": "+expected,StringComparison.Ordinal))==1);
                Click(window,"Vazgeç");
            });
        }
    }

    private static void TestSessionEndWithSettings(Action<string,bool> check,string folder)
    {
        var store=new Store(Path.Combine(folder,"session-end.db"));
        var main=new MainWindow(store,enableServices:false);
        Exception? error=null;
        try
        {
            ShowAndLayout(main);
            main.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>
            {
                var settings=main.OwnedWindows.OfType<SettingsWindow>().Single();
                try
                {
                    var volume=Input(settings,"Alarm ses seviyesi (0–100)");
                    string saved=volume.Text; volume.Text=saved=="80"?"81":"80";
                    check("Session shutdown protects modified settings",!main.TryPrepareExit());
                    volume.Text=saved;
                    var nested=new Window{Owner=settings};
                    nested.Show();
                    try { check("Session shutdown protects a nested settings operation",!main.TryPrepareExit()); }
                    finally { nested.Close(); }
                    check("Unchanged settings allow the session to shut down",main.TryPrepareExit());
                }
                catch(Exception ex){error=ex;}
                finally{settings.Close();}
            }));
            Descendants<Button>(main).Single(b=>AutomationProperties.GetName(b)=="Ayarlar").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(error!=null)throw error;
        }
        finally{main.CloseForSmoke();store.Dispose();}
    }

    private static void TestDisplayedOccurrences(Action<string,bool> check,string folder)
    {
        using var store=new Store(Path.Combine(folder,"occurrences.db"));
        var day=DateTime.Today;
        var weeklyDate=day.AddDays(7).AddHours(9);
        long weeklyId=store.Save(new Reminder{Title="Haftalık",Anchor=weeklyDate,Due=weeklyDate,Repeat=RepeatKind.Weekly,Sound=false});
        long untimedId=store.Save(new Reminder{Title="Yarınki iş",Anchor=day.AddDays(1),Due=day.AddDays(1),DayOnly=true,Sound=false});
        long dailyId=store.Save(new Reminder{Title="Saat verilmemiş günlük iş",Anchor=day.AddDays(-1),Due=day.AddDays(-1),Repeat=RepeatKind.Daily,DayOnly=true,Sound=false});
        store.GenerateDue(Schedule.ToUtc(day.AddDays(-1),TimeZoneInfo.Local),TimeZoneInfo.Local);
        store.GenerateDue(DateTimeOffset.Now,TimeZoneInfo.Local);
        var window=new MainWindow(store,enableServices:false);
        try
        {
            ShowAndLayout(window);
            var list=(ListBox)window.FindName("TaskList");
            ((Button)window.FindName("NavToday")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("Today shows today's untimed repeat when yesterday is still pending",list.Items.Count==1);
            list.SelectedIndex=0;
            var actual=list.SelectedItem!;
            check("Today displays today's own date",Equals(actual.GetType().GetProperty("When")!.GetValue(actual),day.ToString("dd.MM.yyyy",Ui.Tr)));
            ((Button)window.FindName("DoneButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("Completing the Today row leaves yesterday pending and removes only today",
                list.Items.Count==0 && store.Snapshot().Pending.Single(p=>p.ReminderId==dailyId).ScheduledWall==day.AddDays(-1));
            ((Button)window.FindName("NavAll")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Move(string title,DateTime expected,DateTime replacement)
            {
                list.SelectedItem=list.Items.Cast<object>().Single(x=>Equals(x.GetType().GetProperty("Title")!.GetValue(x),title));
                var move=(Button)window.FindName("MoveButton");
                Exception? error=null;bool opened=false;
                Application.Current.Dispatcher.BeginInvoke(new Action(()=>
                {
                    var dialog=Application.Current.Windows.Cast<Window>().SingleOrDefault(x=>x.Title=="Yalnız bu tarihi taşı");
                    try
                    {
                        if(dialog==null)throw new InvalidOperationException("Tarih taşıma penceresi açılmadı.");
                        opened=true;
                        var field=Input(dialog,"Yeni tarih");
                        if(field.Text!=expected.ToString("dd.MM.yyyy"))throw new InvalidOperationException("Listede gösterilen tarih açılmadı.");
                        field.Text=replacement.ToString("dd.MM.yyyy");Click(dialog,"Bu tarihi taşı");
                    }
                    catch(Exception ex){error=ex;}
                    finally{if(dialog?.IsVisible==true)dialog.Close();}
                }),DispatcherPriority.ApplicationIdle);
                move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(error!=null)throw error;
                if(!opened)throw new InvalidOperationException("Tarih taşıma kullanılabilir değil.");
            }
            Move("Haftalık",weeklyDate,weeklyDate.AddDays(-1));
            var first=store.Snapshot().Pending.Single(p=>p.ReminderId==weeklyId);
            Move("Haftalık",weeklyDate.AddDays(-1),weeklyDate.AddDays(1));
            var moved=store.Snapshot().Pending.Single(p=>p.ReminderId==weeklyId);
            check("Moving twice from the actual list edits the same queued occurrence and leaves next week intact",
                moved.Id==first.Id && moved.ScheduledWall==weeklyDate && moved.AvailableAt.LocalDateTime==weeklyDate.AddDays(1) && store.Get(weeklyId)!.Due==weeklyDate.AddDays(7));
            Move("Yarınki iş",day.AddDays(1),day);
            ((Button)window.FindName("NavToday")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("Moving tomorrow's untimed task to today from the list keeps it silent and visible",
                list.Items.Cast<object>().Any(x=>Equals(x.GetType().GetProperty("Title")!.GetValue(x),"Yarınki iş")) &&
                !store.Ready(DateTimeOffset.Now).Any(p=>p.ReminderId==untimedId));
        }
        finally{window.CloseForSmoke();}
    }

    private static void TestStaleCard(Action<string, bool> check, string folder)
    {
        using var store = new Store(Path.Combine(folder, "stale-card.db"));
        var now = DateTimeOffset.Now;
        var original = now.LocalDateTime.AddMinutes(-5);
        long id = store.Save(new Reminder { Title = "Taşınan alarm", Anchor = original, Due = original, Sound = false });
        store.GenerateDue(now, TimeZoneInfo.Local);
        var otherCards = Application.Current.Windows.OfType<AlarmWindow>().ToHashSet();
        var window = new MainWindow(store, enableServices: false);
        try
        {
            var card = Application.Current.Windows.OfType<AlarmWindow>().Single(c => !otherCards.Contains(c));
            card.Update(store.Ready(now));
            var future = original.Date.AddDays(2).AddHours(15);
            store.MoveOccurrence(store.Get(id)!, future, now, TimeZoneInfo.Local);
            // A click can reach the old card before the dispatcher's next refresh.
            card.done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var movedAt = Schedule.ToUtc(future, TimeZoneInfo.Local);
            check("Completing a stale card preserves the moved alarm for its new time",
                store.Get(id)!.State == ReminderState.Active && store.Ready(now).Count == 0 &&
                store.Ready(movedAt).SingleOrDefault() is { Moved: true } alarm && alarm.AvailableAt == movedAt);
            long paused = store.Save(new Reminder { Title="Kategori arası", Category="İş", Anchor=original, Due=original, Sound=false });
            store.GenerateDue(now,TimeZoneInfo.Local);
            card.Update(store.Ready(now));
            var tomorrow = now.LocalDateTime.Date.AddDays(1);
            store.PauseCategory("İş",tomorrow,now,TimeZoneInfo.Local);
            card.done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var resume = Schedule.ToUtc(tomorrow,TimeZoneInfo.Local);
            store.GenerateDue(resume,TimeZoneInfo.Local);
            check("A card clicked after a category break starts preserves the one-off alarm for the return day",
                store.Get(paused)!.State == ReminderState.Active && store.Ready(resume).Any(p=>p.ReminderId==paused));
        }
        finally { window.CloseForSmoke(); }
    }

    private static void TestUntimedEditor(Action<string,bool> check,string folder)
    {
        var day = DateTime.Today;
        var now = day.AddHours(14);
        var silent = new Reminder { Title="Bugünkü iş", Due=day, Anchor=day, DayOnly=true, Sound=false };
        check("The editor uses the calendar day for untimed tasks and the clock for timed alerts",
            EditorWindow.PastDateWarning(silent,now) == null &&
            EditorWindow.PastDateWarning(silent with { Due=day.AddDays(1) },now) == null &&
            EditorWindow.PastDateWarning(silent with { Due=day.AddDays(-1) },now)?.Contains("saatsiz") == true &&
            EditorWindow.PastDateWarning(silent with { DayAlert=true },now)?.Contains("gecikmiş alarm") == true);
        using var store = new Store(Path.Combine(folder,"today-editor.db"));
        var editor = new EditorWindow(null,(r,_)=>{store.Save(r);return true;},silent);
        Modal(editor,()=>
        {
            Input(editor,"Tarih · GG.AA.YYYY").Text = DateTime.Today.ToString("dd.MM.yyyy");
            Click(editor,"Kaydet");
        });
        var saved = store.Load().Single();
        store.GenerateDue(DateTimeOffset.Now,TimeZoneInfo.Local);
        check("Saving today's untimed task through the editor leaves it actionable and silent",
            saved.DayOnly && !saved.DayAlert && saved.Due==DateTime.Today && store.Snapshot().Pending.Count==1 && store.Ready(DateTimeOffset.Now).Count==0);
    }

    private static void TestOccurrenceStatus(Action<string, bool> check, string folder)
    {
        using var store = new Store(Path.Combine(folder, "row-status.db"));
        var day = DateTime.Today;
        var now = DateTimeOffset.Now;
        var previous = day.AddDays(-6).AddHours(9);
        long weekly = store.Save(new Reminder { Title = "Haftalık", Anchor = previous, Due = previous, Repeat = RepeatKind.Weekly, Sound = false });
        store.Save(new Reminder { Title = "Saatli günlük iş", Anchor = day, Due = day, DayOnly = true, DayAlert = true, Sound = false });
        store.Save(new Reminder { Title = "Saatsiz günlük iş", Anchor = day, Due = day, DayOnly = true, Sound = false });
        store.GenerateDue(now, TimeZoneInfo.Local);
        var alarm = store.Ready(now).Single(p => p.ReminderId == weekly);
        store.Act(alarm.Id, AlarmAction.Snooze, now, now.AddDays(3));
        var window = new MainWindow(store, enableServices: false);
        try
        {
            var list = (ListBox)window.FindName("TaskList");
            string Status(string title)
            {
                var row = list.Items.Cast<object>().Single(x => Equals(x.GetType().GetProperty("Title")!.GetValue(x), title));
                return (string)row.GetType().GetProperty("Status")!.GetValue(row)!;
            }
            void Navigate(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Navigate("NavUpcoming");
            check("A future regular occurrence keeps its waiting status when a different occurrence was snoozed",
                Status("Haftalık") == "Bekliyor");
            store.Act(alarm.Id, AlarmAction.Snooze, now, now.AddMinutes(1));
            window.RefreshTheme();
            check("Upcoming displays snoozed status when that exact occurrence is next", Status("Haftalık") == "Ertelendi");
            Navigate("NavOverdue");
            check("An overdue timed day task shows overdue status on its scheduled day", Status("Saatli günlük iş") == "Gecikti");
            Navigate("NavToday");
            check("An untimed task keeps its today status through the day", Status("Saatsiz günlük iş") == "Bugün");
        }
        finally { window.CloseForSmoke(); }
    }

    private static void RestoreScenarios(Action<string, bool> check, string folder, string reportDirectory)
    {
        string activePath = Path.Combine(folder, "restore-active.db"), backup = Path.Combine(folder, "restore-backup.db");
        var oldGlobalMain = Application.Current.MainWindow;
        MainWindow? originalWindow = null; RestoreWindow? previewWindow = null;
        using var active = new Store(activePath);
        active.SetSettings(new Dictionary<string, string> { ["sound_enabled"] = "0", ["auto_backup"] = "0", ["topmost"] = "0" });
        active.SaveNote(new Note { Title = "Mevcut not", Content = "İptalde korunacak" });
        using (var source = new Store(Path.Combine(folder, "restore-source.db")))
        {
            source.SetSettings(new Dictionary<string, string> { ["sound_enabled"] = "0", ["auto_backup"] = "0", ["topmost"] = "0" });
            var due = DateTime.Now.AddMinutes(-2);
            due = new DateTime(due.Year, due.Month, due.Day, due.Hour, due.Minute, 0);
            source.Save(new Reminder { Title = "Geri dönen hatırlatma", Anchor = due, Due = due, Sound = false });
            source.SaveNote(new Note { Title = "Geri dönen not", Content = "Yedekteki tam metin" });
            source.GenerateDue(DateTimeOffset.UtcNow, TimeZoneInfo.Local);
            source.Backup(backup);
        }
        try
        {
            originalWindow = new MainWindow(active, enableServices: false); ShowAndLayout(originalWindow);
            previewWindow = new RestoreWindow(activePath) { Owner = originalWindow };
            ShowAndLayout(previewWindow);
            Await(previewWindow.PreparePathAsync(backup));
            if(previewWindow.CurrentPreview is not {ReminderCount:1,NoteCount:1,ActiveReminderCount:1,PendingAlarmCount:1})
                throw new InvalidOperationException("Restore preview fixture mismatch: "+previewWindow.CurrentPreview+" · "+previewWindow.StatusMessage);
            check("Restore window validates and displays backup counts before changing active data",
                previewWindow.CurrentPreview is { ReminderCount: 1, NoteCount: 1, ActiveReminderCount: 1, PendingAlarmCount: 1 } &&
                active.Load().Count == 0 && active.FindNotes(NoteView.Active).Items.Single().Title == "Mevcut not" &&
                Descendants<Button>(previewWindow).Single(x => Equals(x.Content, "Bu yedeği geri yükle")).IsEnabled);
            check("Restore window warns when the only due reminder is already in the alarm queue",
                previewWindow.CurrentPreview?.OverdueReminderCount == 1 &&
                Descendants<TextBlock>(previewWindow).Any(t=>t.Text.Contains("Yedekte zamanı gelmiş 1 etkin hatırlatma")));
            Capture(previewWindow, Path.Combine(reportDirectory, "restore-preview.png"));
            AppearanceSmokeTests.CheckWindowTheme(check,previewWindow,"Restore preview Graphite");
            Click(previewWindow, "Vazgeç"); previewWindow = null;
            check("Cancelling restore preview preserves current data and leaves no pending recovery",
                active.Load().Count == 0 && active.FindNotes(NoteView.Active).Items.Single().Title == "Mevcut not" &&
                Recovery.RecoverInterrupted(activePath).Outcome == RestoreRecoveryOutcome.None);

            using var prepared = Recovery.Prepare(backup, activePath, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
            Await(originalWindow.RestoreDatabase(prepared, showResult: false));
            var replacement = Application.Current.MainWindow as MainWindow;
            using var verify = new Store(activePath);
            check("Integrated restore replaces the app Store and opens a working main window",
                replacement is not null && !ReferenceEquals(replacement, originalWindow) && replacement.IsVisible &&
                verify.Load().Single().Title == "Geri dönen hatırlatma" &&
                verify.FindNotes(NoteView.Active).Items.Single().Title == "Geri dönen not");
            check("Restored reminders open paused with stored pending alarms held for review",
                verify.Load().Single().State == ReminderState.Paused && verify.Snapshot().Pending.Count == 1 &&
                verify.Ready(DateTimeOffset.UtcNow).Count == 0 && replacement is not null &&
                ((TextBlock)replacement.FindName("PageTitle")).Text == "Duraklatılanlar" &&
                ((ListBox)replacement.FindName("TaskList")).Items.Count == 1);
            check("Integrated restore closes old resources and preserves a healthy database", verify.CheckIntegrity() == "ok" && !originalWindow.IsVisible);
        }
        finally
        {
            previewWindow?.Close();
            if (Application.Current.MainWindow is MainWindow replacement && !ReferenceEquals(replacement, oldGlobalMain))
                replacement.CloseForSmoke(disposeStore: true);
            Application.Current.MainWindow = oldGlobalMain;
            originalWindow?.CloseForSmoke();
        }
    }

    private static void OpenDuplicate(Button button, Action<EditorWindow> inspect)
    {
        Exception? failure = null; bool opened = false;
        Application.Current.Dispatcher.BeginInvoke(new Action(() =>
        {
            var editor = Application.Current.Windows.Cast<Window>().OfType<EditorWindow>().SingleOrDefault();
            try
            {
                if (editor is null) throw new InvalidOperationException("Çoğaltma düzenleyicisi açılmadı.");
                opened = true; editor.UpdateLayout(); inspect(editor);
            }
            catch (Exception ex) { failure = ex; }
            finally { if (editor?.IsVisible == true) editor.Close(); }
        }), DispatcherPriority.ApplicationIdle);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (failure is not null) throw failure;
        if (!opened) throw new InvalidOperationException("Çoğaltma komutu düzenleyici açmadı.");
    }

    private static bool? Modal(Window window, Action action)
    {
        Exception? failure = null; bool handled = false; var elapsed = Stopwatch.StartNew();
        var watchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        watchdog.Tick += (_, _) =>
        {
            if (elapsed.Elapsed < TimeSpan.FromSeconds(15)) return;
            failure ??= new TimeoutException("Önizleme penceresindeki işlem tamamlanmadı.");
            window.Close();
        };
        window.ContentRendered += (_, _) =>
        {
            if (handled) return; handled = true;
            try { window.UpdateLayout(); action(); }
            catch (Exception ex) { failure = ex; window.Close(); }
        };
        watchdog.Start();
        try
        {
            var result = window.ShowDialog();
            if (failure is not null) throw failure;
            if (!handled) throw new InvalidOperationException("Önizleme penceresi çizilemedi.");
            return result;
        }
        finally { watchdog.Stop(); if (window.IsVisible) window.Close(); }
    }

    private static void Await(Task task)
    {
        WaitUntil(() => task.IsCompleted, TimeSpan.FromSeconds(25));
        task.GetAwaiter().GetResult();
    }
    private static void WaitUntil(Func<bool> completed, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (!completed())
        {
            if (elapsed.Elapsed >= timeout) throw new TimeoutException("Windows etkileşim sınaması süresinde tamamlanmadı.");
            Pump(); Thread.Sleep(10);
        }
        Pump();
    }
    private static void ShowAndLayout(Window window) { window.Show(); window.UpdateLayout(); Pump(); }
    private static void Pump() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Click(Window window, string text) => Descendants<Button>(window).Single(x => Equals(x.Content, text)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static TextBox Input(Window window, string label) => Descendants<TextBox>(window).Single(x => AutomationProperties.GetName(x) == label);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static void Capture(Window window, string path)
    {
        window.UpdateLayout(); var surface = (FrameworkElement)window.Content;
        // Render retains the top-level layout margin as an offset. Include that margin
        // in the canvas so the right edge and footer are not cropped from the evidence.
        int width=Math.Max(1,(int)Math.Ceiling(surface.ActualWidth+surface.Margin.Left+surface.Margin.Right));
        int height=Math.Max(1,(int)Math.Ceiling(surface.ActualHeight+surface.Margin.Top+surface.Margin.Bottom));
        var target = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(0,0,width,height));
        target.Render(background); target.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(target));
        using var output = File.Create(path); encoder.Save(output);
    }
}
