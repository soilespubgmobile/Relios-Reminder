using Relios.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShapePath = System.Windows.Shapes.Path;

namespace Relios.App;

/// <summary>Rendered appearance and reachability checks, with no user data or audio playback.</summary>
internal static class AppearanceSmokeTests
{
    private static readonly string[] Themes = { "Graphite", "Soft Slate", "Midnight", "Warm Paper", "Sistem" };

    internal static void Run(Action<string, bool> check, string dataDirectory, string reportDirectory, Action<string> report)
    {
        string folder = Path.Combine(dataDirectory, "appearance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        VerifyEmbeddedSound(check, Path.Combine(folder, "sound"));
        using var store = new Store(Path.Combine(folder, "appearance.db"));
        store.SetSettings(new Dictionary<string, string> { ["sound_enabled"] = "0", ["auto_backup"] = "0", ["topmost"] = "0" });
        Populate(store);
        MainWindow? main = null;
        bool cursorSaved = GetCursorPos(out var oldCursor);
        try
        {
            App.ApplyTheme("Graphite");
            main = new MainWindow(store, enableServices: false);
            Show(main);
            var list = (ListBox)main.FindName("TaskList");
            check("Appearance fixture shows eight offline reminders with varied states", list.Items.Count == 8);
            list.SelectedIndex = 0;
            var primary = (Button)main.FindName("NewReminderButton");
            var selectedNav = (Button)main.FindName("NavAll");
            var idleNav = (Button)main.FindName("NavToday");
            var search = (TextBox)main.FindName("SearchBox");
            foreach (string theme in Themes)
            {
                App.ApplyTheme(theme); main.RefreshTheme(); list.SelectedIndex = 0; main.UpdateLayout(); Pump();
                CheckWindowTheme(check, main, "Main " + theme);
                CheckFocus(check, main, primary, "Primary button " + theme);
                CheckFocus(check, main, selectedNav, "Selected navigation " + theme);
                CheckFocus(check, main, search, "Search field " + theme);
                foreach (var button in new[] { primary, selectedNav, idleNav })
                {
                    if (TryHover(main, button))
                        CheckReadableText(check, button, "Rendered hovered " + button.Name + " " + theme);
                    else
                        report("NOT RUN Hover input unavailable on this desktop: " + button.Name + " " + theme);
                }
                MoveOff(main);
                search.Focus(); Pump();
                if (theme is "Graphite" or "Soft Slate")
                    Capture(main, Path.Combine(reportDirectory, "main-" + theme.Replace(' ', '-') + "-premium.png"));
            }
            App.ApplyTheme("Graphite"); main.RefreshTheme(); list.SelectedIndex = 0;
            main.Width = main.MinWidth; main.Height = main.MinHeight; main.UpdateLayout(); Pump();
            var actions = (Panel)main.FindName("Actions");
            var visibleActions = actions.Children.OfType<Button>().Where(x => x.IsVisible).ToArray();
            check("All main actions stay fully reachable at minimum window size", visibleActions.Length >= 6 && visibleActions.All(x => Inside(x, (FrameworkElement)main.Content)));
            check("Main search and create action stay reachable at minimum size", Inside(search, (FrameworkElement)main.Content) && Inside(primary, (FrameworkElement)main.Content));
            VerifyScrolling(check, list, "Minimum main list");
            check("Main scrolling reveals the final reminder row",
                list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1) is ListBoxItem last && Inside(last, list));
            Descendants<ScrollViewer>(list).First().ScrollToTop(); main.UpdateLayout(); Pump();
            Capture(main, Path.Combine(reportDirectory, "main-minimum.png"));

            InspectNotes(check, store, main, reportDirectory);
            InspectEditor(check, main, reportDirectory);
            InspectSettings(check, store, main, reportDirectory);
            main.CloseForSmoke(); main = null;

            using var emptyStore = new Store(Path.Combine(folder, "empty.db"));
            emptyStore.SetSettings(new Dictionary<string, string> { ["sound_enabled"] = "0", ["auto_backup"] = "0", ["topmost"] = "0" });
            App.ApplyTheme("Graphite");
            main = new MainWindow(emptyStore, enableServices: false);
            Show(main);
            check("Empty state exposes a usable create action and hides selection actions",
                ((ListBox)main.FindName("TaskList")).Items.Count == 0 &&
                ((FrameworkElement)main.FindName("EmptyState")).IsVisible &&
                ((Button)main.FindName("NewReminderButton")).IsEnabled &&
                !((FrameworkElement)main.FindName("Actions")).IsVisible &&
                !((Button)main.FindName("EditButton")).IsEnabled);
            CheckWindowTheme(check, main, "Empty main Graphite");
            Capture(main, Path.Combine(reportDirectory, "main-empty.png"));
            check("Appearance fixture preserves database integrity", store.CheckIntegrity() == "ok");
            report("High contrast system-setting changes were not simulated; the operating system setting was left unchanged.");
        }
        finally
        {
            main?.CloseForSmoke();
            App.ApplyTheme("Graphite");
            if (cursorSaved) SetCursorPos(oldCursor.X, oldCursor.Y);
        }
    }

    private static void Populate(Store store)
    {
        var now = DateTime.Now;
        now = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
        var tomorrow = now.Date.AddDays(1);
        var weekday = tomorrow;
        while (weekday.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) weekday = weekday.AddDays(1);
        var fixtures = new[]
        {
            new Reminder { Title = "Haftalık planı gözden geçir", Category = "İş", Notes = "Öncelikleri belirle ve takvimi düzenle", Anchor = tomorrow.AddHours(9), Due = tomorrow.AddHours(9), Repeat = RepeatKind.Weekly, Pinned = true },
            new Reminder { Title = "Proje toplantısına hazırlan", Category = "İş", Notes = "Gündem ve kısa toplantı notları", Priority = "Yüksek", Anchor = now.AddMinutes(90), Due = now.AddMinutes(90) },
            new Reminder { Title = "Elektrik faturasını kontrol et", Category = "Kişisel", Notes = "Son ödeme tarihini gözden geçir", Priority = "Yüksek", Anchor = now.AddMinutes(-45), Due = now.AddMinutes(-45) },
            new Reminder { Title = "Kitap okumaya zaman ayır", Category = "Kişisel", Notes = "Yarım saatlik sakin bir mola", Anchor = now.AddHours(3), Due = now.AddHours(3), Repeat = RepeatKind.Daily },
            new Reminder { Title = "Kısa bir yürüyüş yap", Category = "Kişisel", Notes = "Uygun olduğunda yeniden etkinleştir", Anchor = weekday.AddHours(17), Due = weekday.AddHours(17), State = ReminderState.Paused, Repeat = RepeatKind.Weekdays },
            new Reminder { Title = "Aylık bütçeyi düzenle", Category = "Finans", Notes = "Gelir, gider ve gelecek ayın planı", Anchor = tomorrow.AddDays(4).AddHours(19), Due = tomorrow.AddDays(4).AddHours(19), Repeat = RepeatKind.Monthly },
            new Reminder { Title = "Günlük notları toparla", Category = "Kişisel", Notes = "Bugünden kalan küçük işleri kaydet", Anchor = now.AddMinutes(-15), Due = now.AddMinutes(-15), Repeat = RepeatKind.Daily },
            new Reminder { Title = "Randevu belgelerini hazırla", Category = "Kişisel", Notes = "Kimlik ve gerekli belgeler", Anchor = tomorrow.AddDays(1).AddHours(10), Due = tomorrow.AddDays(1).AddHours(10) }
        };
        foreach (var reminder in fixtures) store.Save(reminder with { Sound = false });
        store.GenerateDue(DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        var delayed = store.Ready(DateTimeOffset.UtcNow).Single(x => x.Title == "Günlük notları toparla");
        store.Act(delayed.Id, AlarmAction.Snooze, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(25));
        store.SaveNote(new Note
        {
            Title = "Bu haftanın planı", Pinned = true,
            Content = "HAFTANIN ODAĞI\n\nÖnemli işleri küçük ve uygulanabilir adımlara ayır.\n\nPazartesi\n• Haftalık öncelikleri belirle.\n• Proje toplantısının gündemini hazırla.\n\nÇarşamba\n• Devam eden işleri gözden geçir.\n• Gerekli hatırlatmaları güncelle.\n\nCuma\n• Tamamlanan işleri değerlendir.\n• Gelecek haftaya kısa bir not bırak.\n\nKüçük not\nHer işi aynı güne sığdırmak zorunda değilsin."
        });
        store.SaveNote(new Note { Title = "Toplantı notları", Content = "Gündem\n\n1. Tamamlanan işler\n2. Açık sorular\n3. Sonraki adımlar" });
        store.SaveNote(new Note { Title = "Okunacak kitaplar", Content = "Bir sonraki kitap için kısa bir liste.\n\nBitirdiklerimle ilgili düşüncelerimi buraya ekleyeceğim." });
    }

    private static void InspectNotes(Action<string, bool> check, Store store, Window owner, string reportDirectory)
    {
        var notes = new NotesWindow(store, _ => { }) { Owner = owner };
        try
        {
            Show(notes);
            foreach (string theme in Themes)
            {
                App.ApplyTheme(theme); notes.UpdateLayout(); Pump();
                CheckWindowTheme(check, notes, "Notebook " + theme);
                if (theme == "Graphite") Capture(notes, Path.Combine(reportDirectory, "notes-premium.png"));
            }
            App.ApplyTheme("Graphite"); notes.Width = notes.MinWidth; notes.Height = notes.MinHeight; notes.UpdateLayout(); Pump();
            var body = (FrameworkElement)notes.Content;
            var editor = Descendants<TextBox>(notes).Single(x => x.MaxLength == Note.MaxContentLength);
            var actions = Descendants<Button>(notes).Where(x => x.IsVisible && x.IsEnabled).ToArray();
            check("Notebook text and actions remain reachable at minimum window size", editor.ActualHeight >= 120 && Inside(editor, body) && actions.All(x => Inside(x, body)));
            check("Appearance-only notebook inspection leaves no unsaved draft", notes.TrySavePending());
        }
        finally { notes.Close(); }
    }

    private static void InspectEditor(Action<string, bool> check, Window owner, string reportDirectory)
    {
        var when = DateTime.Today.AddDays(1).AddHours(9);
        var editor = new EditorWindow(new Reminder { Id = 12345, Title = "Haftalık planı gözden geçir", Notes = "Öncelikleri belirle ve takvimi düzenle.", Category = "İş", Anchor = when, Due = when, Repeat = RepeatKind.Weekly, Sound = false, Pinned = true }, (_, _) => true) { Owner = owner };
        try
        {
            Show(editor);
            foreach (string theme in Themes)
            {
                App.ApplyTheme(theme); editor.UpdateLayout(); Pump();
                CheckWindowTheme(check, editor, "Reminder editor " + theme);
                if (theme == "Graphite") Capture(editor, Path.Combine(reportDirectory, "editor-premium.png"));
            }
            App.ApplyTheme("Graphite"); editor.Width = editor.MinWidth; editor.Height = editor.MinHeight; editor.UpdateLayout(); Pump();
            var save = Descendants<Button>(editor).Single(x => Equals(x.Content, "Kaydet"));
            save.BringIntoView(); editor.UpdateLayout(); Pump();
            check("Editor save remains reachable by scrolling at minimum window size", Inside(save, (FrameworkElement)editor.Content));
            VerifyScrolling(check, (FrameworkElement)editor.Content, "Minimum reminder editor");
        }
        finally { editor.Close(); }
    }

    private static void InspectSettings(Action<string, bool> check, Store store, Window owner, string reportDirectory)
    {
        var settings = new SettingsWindow(store) { Owner = owner };
        try
        {
            Show(settings);
            var sound = Descendants<CheckBox>(settings).Single(x => Equals(x.Content, "Sesli bildirimler"));
            foreach (string theme in Themes)
            {
                App.ApplyTheme(theme); settings.UpdateLayout(); Pump();
                CheckWindowTheme(check, settings, "Settings " + theme);
                sound.IsChecked = false; settings.UpdateLayout();
                var box = (Border?)sound.Template.FindName("CheckChrome", sound);
                check("Unchecked checkbox has a visible themed outline " + theme,
                    box is not null && BrushContrast(box.BorderBrush, BackgroundBehind(box)) >= 3);
                sound.IsChecked = true; settings.UpdateLayout();
                var mark = sound.Template.FindName("CheckMark", sound) as ShapePath;
                check("Checked checkbox has a visible themed mark " + theme,
                    box is not null && mark is not null && mark.IsVisible && BrushContrast(mark.Stroke ?? mark.Fill, BackgroundBehind(box)) >= 3);
                sound.IsChecked = false;
                VerifyScrolling(check, (FrameworkElement)settings.Content, "Settings " + theme);
                ((ScrollViewer)settings.Content).ScrollToTop(); settings.UpdateLayout(); Pump();
                if (theme == "Graphite") Capture(settings, Path.Combine(reportDirectory, "settings-premium.png"));
            }
            App.ApplyTheme("Graphite"); settings.Width = settings.MinWidth; settings.Height = settings.MinHeight; settings.UpdateLayout(); Pump();
            var close = Descendants<Button>(settings).Single(x => Equals(x.Content, "Kapat"));
            close.BringIntoView(); settings.UpdateLayout(); Pump();
            check("Settings close action remains reachable at minimum window size", Inside(close, (FrameworkElement)settings.Content));
        }
        finally { settings.Close(); }
    }

    internal static void CheckWindowTheme(Action<string, bool> check, Window window, string label)
    {
        window.UpdateLayout();
        CheckReadableText(check, window, "Rendered text contrast " + label);
        var inputs = Descendants<TextBox>(window).Where(x => x.IsVisible && x.IsEnabled).ToArray();
        if (inputs.Length > 0)
            check("Text fields use readable themed surfaces " + label, inputs.All(x =>
                x.Template.FindName("InputChrome", x) is Border chrome && BrushContrast(x.Foreground, BackgroundBehind(chrome)) >= 4.5));
    }

    private static void CheckReadableText(Action<string, bool> check, DependencyObject root, string label)
    {
        var text = Descendants<TextBlock>(root).Where(x => x.IsVisible && x.IsEnabled && !string.IsNullOrWhiteSpace(x.Text) && !x.FontFamily.Source.Contains("Icons", StringComparison.OrdinalIgnoreCase)).ToArray();
        var worst = text.Select(x => (Element: x, Ratio: BrushContrast(x.Foreground, BackgroundBehind(x)))).OrderBy(x => x.Ratio).FirstOrDefault();
        check(label + (worst.Element is null ? " (no rendered text)" : $" (minimum {worst.Ratio:F2}:1; {worst.Element.Text.Replace('\n', ' ').Substring(0, Math.Min(48, worst.Element.Text.Length))})"),
            text.Length > 0 && worst.Ratio >= 4.5);
    }

    private static void CheckFocus(Action<string, bool> check, Window owner, Control control, string label)
    {
        Size before = control.RenderSize;
        owner.Activate(); control.Focus(); Keyboard.Focus(control); owner.UpdateLayout(); Pump();
        var ring = control.Template.FindName("FocusRing", control) as Border;
        check("Keyboard focus stays visible without resizing " + label,
            control.IsKeyboardFocusWithin && control.RenderSize == before && ring is not null && ring.IsVisible && ring.BorderThickness.Left >= 1 &&
            BrushContrast(ring.BorderBrush, BackgroundBehind(ring)) >= 3);
    }

    private static void VerifyScrolling(Action<string, bool> check, FrameworkElement root, string label)
    {
        var scroll = root as ScrollViewer ?? Descendants<ScrollViewer>(root).First(x => x.ScrollableHeight > 0);
        scroll.ScrollToTop(); scroll.UpdateLayout(); Pump();
        double before = scroll.VerticalOffset;
        scroll.ScrollToEnd(); scroll.UpdateLayout(); Pump();
        var bar = Descendants<ScrollBar>(scroll).FirstOrDefault(x => x.Orientation == Orientation.Vertical && x.IsVisible);
        var thumb = bar is null ? null : Descendants<Thumb>(bar).FirstOrDefault();
        var chrome = thumb?.Template.FindName("ThumbChrome", thumb) as Border;
        check("Scrolling reaches additional content with a visible themed thumb " + label,
            scroll.ScrollableHeight > 0 && scroll.VerticalOffset > before && chrome is not null && chrome.IsVisible &&
            chrome.ActualHeight >= 12 && BrushContrast(chrome.Background, BackgroundBehind(bar!)) >= 3);
    }

    private static bool Inside(FrameworkElement element, FrameworkElement surface)
    {
        var bounds = element.TransformToAncestor(surface).TransformBounds(new Rect(element.RenderSize));
        return element.IsVisible && element.ActualHeight >= 24 && element.ActualWidth >= 24 &&
            bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= surface.ActualWidth + 1 && bounds.Bottom <= surface.ActualHeight + 1;
    }

    private static Color BackgroundBehind(DependencyObject element)
    {
        Color front = Colors.Transparent;
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            Brush? brush = current switch { Border b => b.Background, Panel p => p.Background, Control c => c.Background, TextBlock t => t.Background, _ => null };
            if (brush is not SolidColorBrush solid || solid.Color.A == 0) continue;
            front = Blend(front, solid.Color);
            if (front.A == 255) return front;
        }
        return Blend(front, ((SolidColorBrush)Application.Current.Resources["Bg"]).Color);
    }

    private static double BrushContrast(Brush? foreground, Color background) => foreground is SolidColorBrush solid ? Contrast(Blend(solid.Color, background), background) : 0;
    private static Color Blend(Color front, Color back)
    {
        double f = front.A / 255d, b = back.A / 255d, alpha = f + b * (1 - f);
        if (alpha == 0) return Colors.Transparent;
        byte Channel(byte a, byte z) => (byte)Math.Round((a * f + z * b * (1 - f)) / alpha);
        return Color.FromArgb((byte)Math.Round(alpha * 255), Channel(front.R, back.R), Channel(front.G, back.G), Channel(front.B, back.B));
    }
    private static double Contrast(Color first, Color second)
    {
        static double Linear(byte value) { double n = value / 255d; return n <= 0.04045 ? n / 12.92 : Math.Pow((n + 0.055) / 1.055, 2.4); }
        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static void VerifyEmbeddedSound(Action<string, bool> check, string folder)
    {
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        check("Single executable contains an accessible application icon", icon is not null && icon.Width > 0 && icon.Height > 0);
        string path = AlarmSound.EnsureAvailable(folder);
        byte[] expected = File.ReadAllBytes(path);
        check("Single executable supplies a valid WAV without loose program assets",
            expected.Length > 44 && Encoding.ASCII.GetString(expected, 0, 4) == "RIFF" && Encoding.ASCII.GetString(expected, 8, 4) == "WAVE" &&
            string.Equals(Path.GetDirectoryName(path), Path.Combine(Path.GetFullPath(folder), "Cache"), StringComparison.OrdinalIgnoreCase));
        DateTime written = File.GetLastWriteTimeUtc(path);
        check("Valid embedded alarm cache is reused without rewriting", AlarmSound.EnsureAvailable(folder) == path && File.GetLastWriteTimeUtc(path) == written && File.ReadAllBytes(path).SequenceEqual(expected));
        byte[] damaged = (byte[])expected.Clone(); damaged[^1] ^= 0x5a; File.WriteAllBytes(path, damaged);
        check("Same-length damaged alarm cache is restored from embedded bytes", AlarmSound.EnsureAvailable(folder) == path && File.ReadAllBytes(path).SequenceEqual(expected));
        File.Delete(path);
        check("Deleted alarm cache is recreated without internet or playback", AlarmSound.EnsureAvailable(folder) == path && File.ReadAllBytes(path).SequenceEqual(expected));
    }

    internal static void Capture(Window window, string path)
    {
        window.UpdateLayout(); var surface = (FrameworkElement)window.Content;
        int width = Math.Max(1, (int)Math.Ceiling(surface.ActualWidth + surface.Margin.Left + surface.Margin.Right));
        int height = Math.Max(1, (int)Math.Ceiling(surface.ActualHeight + surface.Margin.Top + surface.Margin.Bottom));
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        target.Render(background); target.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(target));
        using var output = File.Create(path); encoder.Save(output);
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
    private static void Show(Window window) { window.Show(); window.UpdateLayout(); Pump(); }
    private static void Pump() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static bool TryHover(Window owner, FrameworkElement element)
    {
        owner.Activate(); element.BringIntoView(); owner.UpdateLayout();
        Point point = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        if (!SetCursorPos((int)Math.Round(point.X), (int)Math.Round(point.Y))) return false;
        var elapsed = Stopwatch.StartNew();
        while (!element.IsMouseOver && elapsed.Elapsed < TimeSpan.FromMilliseconds(300)) { Mouse.Synchronize(); Pump(); Thread.Sleep(10); }
        owner.UpdateLayout(); Pump(); return element.IsMouseOver;
    }
    private static void MoveOff(Window owner)
    {
        Point point = owner.PointToScreen(new Point(2, 2));
        SetCursorPos((int)point.X, (int)point.Y); Mouse.Synchronize(); Pump();
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { internal int X; internal int Y; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}
