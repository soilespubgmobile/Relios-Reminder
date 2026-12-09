using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Relios.Core;

namespace Relios.App;

/// <summary>Runs only with the explicit --smoke-test argument, against a new temporary database.</summary>
internal static class SmokeTests
{
    internal static int Run(string reportPath, string dataDirectory)
    {
        var report = new StringBuilder();
        MainWindow? main = null;
        NotesWindow? notes = null;
        AlarmWindow? alarm = null;
        EditorWindow? editor = null;
        SettingsWindow? settings = null;
        Store? store = null;
        int passed = 0;
        var bindingErrors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        void Check(string name, bool condition)
        {
            if (!condition) throw new InvalidOperationException(name);
            report.AppendLine("PASS " + name);
            passed++;
        }
        try
        {
            reportPath = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
            Directory.CreateDirectory(dataDirectory);
            store = new Store(Path.Combine(dataDirectory, "smoke.db"));
            store.SetSettings(new Dictionary<string, string> { ["sound_enabled"] = "0", ["auto_backup"] = "0", ["topmost"] = "0" });
            var now = DateTimeOffset.UtcNow;
            var future = DateTime.Now.AddHours(2);
            future = new DateTime(future.Year, future.Month, future.Day, future.Hour, future.Minute, 0);
            long reminderId = store.Save(new Reminder { Title = "Örnek hatırlatma", Notes = "Türkçe karakterler: ğüşiöç İI", Anchor = future, Due = future, Repeat = RepeatKind.Daily });
            store.Save(new Reminder { Title = "Haftalık plan", Category = "İş", Anchor = future.AddDays(1), Due = future.AddDays(1), Repeat = RepeatKind.Weekly, Pinned = true });

            App.ApplyTheme("Graphite");
            main = new MainWindow(store, enableServices: false);
            ShowAndLayout(main);
            var tasks = (ListBox)main.FindName("TaskList");
            Check("Main window loads real reminder rows", tasks.Items.Count == 2);
            var search = (TextBox)main.FindName("SearchBox");
            search.Text = "ÖRNEK";
            Pump();
            Check("Turkish reminder search filters rendered list", tasks.Items.Count == 1);
            tasks.SelectedIndex = 0;
            ((Button)main.FindName("PauseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("Pause button changes persisted reminder state", store.Get(reminderId)!.State == ReminderState.Paused);
            ((Button)main.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("Undo button restores persisted reminder state", store.Get(reminderId)!.State == ReminderState.Active);
            search.Text = "";
            Pump();

            foreach (string theme in new[] { "Graphite", "Soft Slate", "Midnight", "Warm Paper", "Sistem" })
            {
                App.ApplyTheme(theme);
                main.RefreshTheme();main.UpdateLayout();
                Check("Readable foreground contrast: " + theme, Contrast(ColorOf("Fg"), ColorOf("Bg")) >= 4.5);
                Check("Readable secondary text contrast: " + theme, Contrast(ColorOf("Muted"), ColorOf("Bg")) >= 4.5);
                var primary=(Button)main.FindName("NewReminderButton");
                var primaryText=Descendants<TextBlock>(primary).First();
                Check("Rendered primary button contrast: "+theme,Contrast(((SolidColorBrush)primaryText.Foreground).Color,((SolidColorBrush)primary.Background).Color)>=4.5);
                var navigation=(Button)main.FindName("NavAll");
                var navigationText=Descendants<TextBlock>(navigation).First();
                Check("Rendered selected navigation contrast: "+theme,Contrast(((SolidColorBrush)navigationText.Foreground).Color,((SolidColorBrush)navigation.Background).Color)>=4.5);
                if (theme is "Graphite" or "Soft Slate") Capture(main, Path.Combine(Path.GetDirectoryName(reportPath)!, "main-" + theme.Replace(' ', '-') + ".png"));
            }
            App.ApplyTheme("Graphite");
            main.Width = main.MinWidth;
            main.Height = main.MinHeight;
            main.UpdateLayout();
            Check("Main window remains measurable at minimum size", main.ActualWidth >= main.MinWidth && tasks.ActualHeight > 70);

            editor = new EditorWindow(null, (_, _) => true);
            ShowAndLayout(editor);
            var recurrence = Descendants<ComboBox>(editor).First();
            recurrence.IsDropDownOpen = true;
            Pump();
            Check("Recurrence dropdown opens with all supported rules", recurrence.IsDropDownOpen && recurrence.Items.Count == 11);
            recurrence.IsDropDownOpen = false;
            editor.Close();
            editor = null;
            var precise=future.AddSeconds(45);
            var original=new Reminder{Id=123,Title="Precise anchor",Notes="  preserved note\n\n",Anchor=precise,Due=precise,Repeat=RepeatKind.Daily};
            Reminder? edited=null;bool resetRequested=true;
            editor=new EditorWindow(original,(result,reset)=>{edited=result;resetRequested=reset;return true;});
            ShowAndLayout(editor);
            Descendants<TextBox>(editor).Single(x=>AutomationProperties.GetName(x)=="Hatırlatma başlığı").Text="Updated title";
            Descendants<Button>(editor).Single(x=>Equals(x.Content,"Kaydet")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("Title-only edit preserves precise schedule and note whitespace",edited!=null&&edited.Anchor==precise&&edited.Due==precise&&edited.Notes==original.Notes&&!resetRequested);
            editor=null;
            settings = new SettingsWindow(store);
            ShowAndLayout(settings);
            Check("Settings window loads validated preferences", Descendants<ComboBox>(settings).Any(x => Equals(x.SelectedItem, "Graphite")));
            settings.Close();
            settings = null;

            notes = new NotesWindow(store, _ => { });
            ShowAndLayout(notes);
            notes.RunSmokeScenario();
            Check("Notebook controls save, search, archive, restore and retain a conflicting edit", notes.TrySavePending());
            Capture(notes, Path.Combine(Path.GetDirectoryName(reportPath)!, "notes.png"));
            notes.Close();
            notes = null;

            var due = DateTime.Now.AddMinutes(-2);
            due = new DateTime(due.Year, due.Month, due.Day, due.Hour, due.Minute, 0);
            store.Save(new Reminder { Title = "Günlük planı gözden geçir", Notes = "Bugünün önceliklerini ve bekleyen işleri kontrol et.", Category = "Kişisel", Anchor = due, Due = due, Sound = false });
            store.GenerateDue(DateTimeOffset.UtcNow, TimeZoneInfo.Local);
            alarm = new AlarmWindow((pending, operation, until) => { store.Act(pending.Id, operation, DateTimeOffset.UtcNow, until); return true; }, store.Setting, (items, at) => store.RecordShown(items, at));
            alarm.Update(store.Ready(DateTimeOffset.UtcNow));
            ShowAndLayout(alarm);
            Check("Due alarm window appears and records presentation", alarm.IsVisible && store.History().Any(x => x.Action == "Alarm penceresinde gösterildi"));
            Check("First notification opens in the bottom-right corner of the Windows work area", InNotificationCorner(alarm));
            var area = SystemParameters.WorkArea;
            alarm.Left = area.Left + 4;
            alarm.Top = area.Top + 4;
            alarm.Update(store.Ready(DateTimeOffset.UtcNow));
            Pump();
            Check("Updating an open notification preserves its user-chosen position", Math.Abs(alarm.Left - area.Left - 4) < 2 && Math.Abs(alarm.Top - area.Top - 4) < 2);
            alarm.Hide();
            alarm.Reveal();
            Pump();
            Check("Reopening the hidden alarm center returns it to the notification corner", InNotificationCorner(alarm));
            Check("Single notification uses the compact card without a taskbar entry or empty queue", alarm.ActualWidth <= 381 && alarm.ActualHeight < 300 && !alarm.ShowInTaskbar && !alarm.ShowActivated && !alarm.list.IsVisible && alarm.headline.Text == "Günlük planı gözden geçir");
            Check("Card shows the selected reminder's note and category", alarm.detail.IsVisible && alarm.detail.Text.Contains("önceliklerini") && alarm.metadata.Text.Contains("Kişisel"));
            Capture(alarm, Path.Combine(Path.GetDirectoryName(reportPath)!, "bildirim-karti.png"));
            alarm.more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check("Additional actions expand above the taskbar", alarm.extraActions.IsVisible && InNotificationCorner(alarm));
            alarm.more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check("Collapsing additional actions retains the bottom edge", !alarm.extraActions.IsVisible && InNotificationCorner(alarm));
            Descendants<Button>(alarm).Single(x => Equals(x.Content, "5 dk ertele")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("Snooze button persists delay and removes ready alarm", store.Ready(DateTimeOffset.UtcNow).Count == 0 && store.Snapshot().Pending.Any(x => x.Snoozed));
            var snoozed = store.Snapshot().Pending.Single(x => x.Snoozed);
            alarm.Update(store.Ready(snoozed.AvailableAt.AddSeconds(1)));
            Pump();
            Check("A snoozed notification returns to the compact corner", InNotificationCorner(alarm));
            Descendants<Button>(alarm).Single(x => Equals(x.Content, "Tamamla")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("Complete button acknowledges persisted alarm", store.Snapshot().Pending.Count == 0);
            alarm.CloseForExit();
            alarm = null;
            store.SetSettings(new Dictionary<string,string>{["sound_enabled"]="1",["volume"]="0"});
            alarm=new AlarmWindow((_,_,_)=>true,store.Setting);
            var audible=new PendingAlarm(-10,-10,"Audible fixture","","Test","Normal",DateTime.Now,DateTimeOffset.UtcNow,true,false);
            var silent=audible with{Id=-11,ReminderId=-11,Title="Silent fixture",Sound=false};
            alarm.Update(new List<PendingAlarm>{audible});
            alarm.more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Descendants<Button>(alarm).Single(x=>Equals(x.Content,"Sesi sustur")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            alarm.Update(new List<PendingAlarm>{audible,silent});
            Check("Silent newcomer does not unmute an existing alarm",alarm.IsMuted);
            var lead = silent with { LeadDays = 2, Priority = "Kritik" };
            alarm.Update(new List<PendingAlarm>{lead}); Pump();
            Check("The advance notice offers dismissal and shows its own priority and lead time",
                Equals(alarm.done.Content, "Ön uyarıyı kapat") && alarm.metadata.Text.Contains("Kritik") && alarm.metadata.Text.Contains("2 gün önceden") && !alarm.detail.IsVisible);
            alarm.CloseForExit();alarm=null;
            bool undoAvailable = false, undone = false;
            alarm = new AlarmWindow((_,_,_) => { undoAvailable = true; return true; }, store.Setting,
                undo: () => { undone = true; }, canUndo: () => undoAvailable);
            alarm.Update(new List<PendingAlarm>{silent});
            alarm.done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check("Completing the last reminder exposes undo directly on the card", alarm.undoButton.IsVisible && !alarm.primaryActions.IsVisible && alarm.headline.Text == "Hatırlatma tamamlandı");
            alarm.undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("Card undo invokes the normal completion history action", undone);
            alarm.CloseForExit();alarm=null;
            long customTarget=0;
            alarm=new AlarmWindow((pending,_,_)=>{customTarget=pending.Id;return true;},store.Setting);
            var first=audible with{Id=-20,ReminderId=-20,Sound=false,Title="Original selection",AvailableAt=DateTimeOffset.UtcNow.AddMinutes(-2)};
            var second=silent with{Id=-21,ReminderId=-21,AvailableAt=DateTimeOffset.UtcNow.AddMinutes(-1)};
            alarm.Update(new List<PendingAlarm>{first,second}); Pump();
            Check("Multiple reminders expose a keyboard-selectable queue", alarm.list.IsVisible && alarm.list.ActualHeight > 35);
            alarm.list.SelectedIndex = 1;
            Check("Selecting an alarm changes the card headline", alarm.headline.Text == second.Title);
            alarm.list.SelectedIndex = 0;
            alarm.dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check("Dismissing the card hides it without taking an alarm action", !alarm.IsVisible && customTarget == 0);
            alarm.Reveal(); Pump();
            Check("Explicitly reopening the card preserves the queue and selection", alarm.IsVisible && alarm.list.Items.Count == 2 && alarm.headline.Text == first.Title);
            alarm.more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Application.Current.Dispatcher.BeginInvoke(new Action(()=>{
                var dialog=Application.Current.Windows.OfType<Window>().Single(x=>x.Title=="Özel erteleme");
                alarm.Update(new List<PendingAlarm>{second});
                Descendants<Button>(dialog).Single(x=>Equals(x.Content,"Ertele")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }),DispatcherPriority.ApplicationIdle);
            Descendants<Button>(alarm).Single(x=>Equals(x.Content,"Özel zaman")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("Custom snooze retains original target during list refresh",customTarget==first.Id);
            alarm.CloseForExit();alarm=null;
            Pump();
            TestCardDeliveryActions(Check, dataDirectory);
            FeatureSmokeTests.Run(Check,dataDirectory,Path.GetDirectoryName(reportPath)!);
            AppearanceSmokeTests.Run(Check,dataDirectory,Path.GetDirectoryName(reportPath)!,message=>report.AppendLine(message));
            SoundSmokeTests.Run(Check,dataDirectory,Path.GetDirectoryName(reportPath)!,message=>report.AppendLine(message));
            Check("WPF bindings report no errors", bindingErrors.Messages.Count == 0);
            Check("Database integrity after UI scenarios", store.CheckIntegrity() == "ok");
            report.AppendLine($"RESULT: {passed}/{passed} PASS");
            report.AppendLine("Windows WPF process, real controls and temporary SQLite database were exercised.");
            report.AppendLine("Sound selection and playback lifecycle use a silent recording player; physical output and perceived loudness were not measured.");
            report.AppendLine("Actual speaker output, hardware sleep/wake, DPI devices and long-duration operation were not tested here.");
            report.AppendLine("Normal Windows login/startup and tray interaction were not exercised by these isolated UI tests.");
            File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
            return 0;
        }
        catch (Exception ex)
        {
            report.AppendLine("FAIL " + ex);
            foreach (var message in bindingErrors.Messages) report.AppendLine("BINDING " + message);
            try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
            return 1;
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
            alarm?.CloseForExit();
            editor?.Close();
            settings?.Close();
            notes?.Close();
            main?.CloseForSmoke();
            store?.Dispose();
            try { if (Directory.Exists(dataDirectory)) Directory.Delete(dataDirectory, true); } catch { }
        }
    }

    private static void TestCardDeliveryActions(Action<string, bool> check, string folder)
    {
        using var store = new Store(Path.Combine(folder, "card-delivery.db"));
        var day = new DateTime(2031, 1, 17);
        var original = day.AddHours(23).AddMinutes(50);
        var deferred = day.AddDays(1).AddMinutes(15);
        var now = Schedule.ToUtc(deferred, TimeZoneInfo.Local);
        var deadline = day.AddDays(2);
        var id = store.Save(new Reminder { Title="Ertelenmiş kontrol", Anchor=original, Due=original, Sound=false });
        var leadId = store.Save(new Reminder { Title="Ön uyarı kontrolü", Anchor=deadline, Due=deadline, LeadDays="1", Sound=false });
        var first = Schedule.ToUtc(original, TimeZoneInfo.Local);
        store.GenerateDue(first, TimeZoneInfo.Local);
        var pending = store.Ready(first).Single(p => p.ReminderId == id);
        store.Act(pending.Id, AlarmAction.Snooze, first, now);
        store.GenerateDue(now, TimeZoneInfo.Local);
        var card = new AlarmWindow((p, op, until) => { store.Act(p.Id, op, now, until); return true; }, store.Setting);
        try
        {
            card.Update(store.Ready(now)); ShowAndLayout(card);
            TextBlock SelectRow(string title)
            {
                var row = Descendants<ListBoxItem>(card.list)
                    .Single(r => Descendants<TextBlock>(r).Any(t => t.Text.Contains(title)));
                row.IsSelected = true;
                return Descendants<TextBlock>(row).First(t => t.Text.Contains(title));
            }
            var delayedRow = SelectRow("Ertelenmiş kontrol");
            check("Snoozed queue row and selected card both show the new date and time across midnight",
                delayedRow.Text.Contains(deferred.ToString("dd.MM HH:mm", Ui.Tr)) &&
                card.metadata.Text.Contains(deferred.ToString("dd MMM HH:mm", Ui.Tr)) &&
                store.Snapshot().Pending.Single().ScheduledWall == original);
            card.more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            var skip = Descendants<Button>(card).Single(b => Equals(b.Content, "Bu tekrarı atla"));
            check("Skip is available for a normal alarm in a mixed queue", skip.IsVisible);
            SelectRow("Ön uyarı kontrolü");
            check("Advance notice hides skip while keeping dismissal and snooze available",
                !skip.IsVisible && card.done.IsVisible && Equals(card.done.Content, "Ön uyarıyı kapat") && card.snooze.IsVisible);
            card.done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            check("Dismissing the notice restores skip for the remaining ordinary alarm",
                skip.IsVisible && card.headline.Text == "Ertelenmiş kontrol" && store.Ready(now).Single().ReminderId == id);
            var due = Schedule.ToUtc(deadline, TimeZoneInfo.Local);
            store.GenerateDue(due, TimeZoneInfo.Local);
            check("Dismissing an advance notice leaves the actual scheduled occurrence deliverable",
                store.Ready(due).Any(p => p.ReminderId == leadId && p.LeadDays == 0));
        }
        finally { card.CloseForExit(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowBounds { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out WindowBounds bounds);

    private static bool InNotificationCorner(Window window)
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        if (screen is null || !GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var bounds)) return false;
        var area = screen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(window);
        return bounds.Left >= area.Left && bounds.Top >= area.Top &&
            Math.Abs(area.Right - bounds.Right - 12 * dpi.DpiScaleX) <= 2 &&
            Math.Abs(area.Bottom - bounds.Bottom - 12 * dpi.DpiScaleY) <= 2;
    }

    private static void ShowAndLayout(Window window) { window.Show(); window.UpdateLayout(); Pump(); }
    private static void Pump() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static Color ColorOf(string name) => ((SolidColorBrush)Application.Current.Resources[name]).Color;
    private static double Contrast(Color first, Color second)
    {
        static double Linear(byte value) { double n = value / 255d; return n <= 0.04045 ? n / 12.92 : Math.Pow((n + 0.055) / 1.055, 2.4); }
        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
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
        window.UpdateLayout();
        var surface=(FrameworkElement)window.Content;
        int width=Math.Max(1,(int)Math.Ceiling(surface.ActualWidth+surface.Margin.Left+surface.Margin.Right));
        int height=Math.Max(1,(int)Math.Ceiling(surface.ActualHeight+surface.Margin.Top+surface.Margin.Bottom));
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background=new DrawingVisual();
        using(var drawing=background.RenderOpen())drawing.DrawRectangle(window.Background,null,new Rect(0,0,width,height));
        target.Render(background);target.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var output = File.Create(path);
        encoder.Save(output);
    }
    private sealed class BindingErrors : TraceListener
    {
        internal List<string> Messages { get; } = new();
        public override void Write(string? message) { if (!string.IsNullOrWhiteSpace(message)) Messages.Add(message); }
        public override void WriteLine(string? message) => Write(message);
    }
}
