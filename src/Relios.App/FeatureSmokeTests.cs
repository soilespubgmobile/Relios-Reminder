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
        RestoreScenarios(check, folder, reportDirectory);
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
            check("Restore window validates and displays backup counts before changing active data",
                previewWindow.CurrentPreview is { ReminderCount: 1, NoteCount: 1, ActiveReminderCount: 1, PendingAlarmCount: 1 } &&
                active.Load().Count == 0 && active.FindNotes(NoteView.Active).Items.Single().Title == "Mevcut not" &&
                Descendants<Button>(previewWindow).Single(x => Equals(x.Content, "Bu yedeği geri yükle")).IsEnabled);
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
