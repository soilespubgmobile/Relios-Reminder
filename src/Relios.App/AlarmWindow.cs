using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Relios.Core;

namespace Relios.App;

internal sealed class AlarmWindow : Window
{
    private readonly Func<PendingAlarm, AlarmAction, DateTimeOffset?, bool> action;
    private readonly Func<string, string, string> setting;
    private readonly Action<IReadOnlyList<PendingAlarm>, DateTimeOffset>? shown;
    private readonly ListBox list;
    private readonly TextBlock header, detail, error;
    private readonly MediaPlayer player = new();
    private readonly HashSet<(long Id, DateTimeOffset Available)> shownHere = new();
    private List<PendingAlarm> items = new();
    private long? hiddenAt, lastSoundAt;
    private bool ending, muted, soundActive;

    internal AlarmWindow(Func<PendingAlarm, AlarmAction, DateTimeOffset?, bool> action,
        Func<string, string, string> setting,
        Action<IReadOnlyList<PendingAlarm>, DateTimeOffset>? shown = null)
    {
        this.action = action;
        this.setting = setting;
        this.shown = shown;
        Ui.Window(this, "Relios Reminder · Alarm merkezi", 550, 500);
        ShowActivated = false;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 500;
        MinHeight = 470;
        Topmost = true;
        var root = new Grid { Margin = new Thickness(20) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });
        var top = new StackPanel();
        header = Ui.Text("Hatırlatmalar", 22, "Fg", true);
        top.Children.Add(header);
        top.Children.Add(Ui.Text("Tamamla, ertele veya bu tekrarı atla. Kapatmak görevi tamamlamaz.", 12, "Muted"));
        root.Children.Add(top);
        list = new ListBox { Margin = new Thickness(0, 10, 0, 10), DisplayMemberPath = "Label" };
        AutomationProperties.SetName(list, "Bekleyen alarmlar");
        Grid.SetRow(list, 1);
        root.Children.Add(list);
        detail = Ui.Text("", 13, "Muted");
        detail.MaxHeight = 90;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetRow(detail, 2);
        root.Children.Add(detail);
        var buttons = new WrapPanel();
        foreach (int minutes in new[] { 5, 10, 15, 30, 60 })
            buttons.Children.Add(Ui.Button(minutes == 60 ? "1 saat" : $"{minutes} dk", () => Act(AlarmAction.Snooze, DateTimeOffset.UtcNow.AddMinutes(minutes))));
        buttons.Children.Add(Ui.Button("Özel zaman", Custom));
        buttons.Children.Add(Ui.Button("Sesi sustur", () => { muted = true; StopSound(); }));
        buttons.Children.Add(Ui.Button("Bu tekrarı atla", () => Act(AlarmAction.Skip, null)));
        buttons.Children.Add(Ui.Button("Tamamla", () => Act(AlarmAction.Complete, null), true));
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);
        error = Ui.Text("", 12, "Bad");
        Grid.SetRow(error, 4);
        root.Children.Add(error);
        Content = root;
        list.SelectionChanged += (_, _) => detail.Text = Selected?.Notes ?? "";
        Closing += OnClosing;
        Closed += (_, _) => player.Close();
        StateChanged += (_, _) => MarkShown();
        player.MediaFailed += (_, _) => { if (soundActive && !muted && IsVisible) FallbackSound(); };
    }

    internal bool IsMuted => muted;
    private sealed record AlarmRow(PendingAlarm Item, string Label);
    private PendingAlarm? Selected => (list.SelectedItem as AlarmRow)?.Item;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (ending) return;
        e.Cancel = true;
        Hide();
        StopSound();
        hiddenAt = Stopwatch.GetTimestamp();
    }

    internal void CloseForExit() { ending = true; StopSound(); Close(); }

    internal void Reveal()
    {
        hiddenAt = null;
        if (items.Count == 0) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        MarkShown();
    }

    internal void Update(List<PendingAlarm> alarms)
    {
        var now = DateTimeOffset.UtcNow;
        var known = items.Select(x => (x.Id, x.AvailableAt)).ToHashSet();
        var incoming = alarms.Select(x => (x.Id, x.AvailableAt)).ToHashSet();
        var freshSounds = alarms.Where(x => x.Sound && !known.Contains((x.Id, x.AvailableAt))).ToList();
        bool fresh = incoming.Any(key => !known.Contains(key));
        bool freshAudible = freshSounds.Count > 0 && SoundAllowed(freshSounds);
        if (!items.SequenceEqual(alarms))
        {
            var selected = Selected?.Id;
            items = alarms;
            shownHere.RemoveWhere(key => !incoming.Contains(key));
            var rows = alarms.OrderByDescending(x => x.Priority == "Kritik").ThenBy(x => x.AvailableAt)
                .Select(x => new AlarmRow(x, $"{x.ScheduledWall:dd.MM HH:mm}  ·  {x.Title}  ·  {x.Priority}" + (x.Snoozed ? " · Ertelendi" : ""))).ToList();
            list.ItemsSource = rows;
            list.SelectedItem = rows.FirstOrDefault(x => x.Item.Id == selected) ?? rows.FirstOrDefault();
            if (fresh) hiddenAt = null;
            if (freshAudible) muted = false;
        }
        int late = alarms.Count(x => now - x.AvailableAt >= TimeSpan.FromMinutes(1));
        header.Text = $"{alarms.Count} hatırlatma" + (late > 0 ? $" · {late} gecikmiş" : "");
        if (alarms.Count == 0)
        {
            if (IsVisible) Hide();
            StopSound();
            muted = false;
            return;
        }
        Topmost = setting("topmost", "1") == "1";
        bool showAgain = !IsVisible && (hiddenAt == null || Stopwatch.GetElapsedTime(hiddenAt.Value) >= TimeSpan.FromMinutes(1));
        if (showAgain) Show();
        MarkShown();
        if (!muted && (freshAudible || (showAgain && !fresh && alarms.Any(x => x.Sound) && SoundAllowed(alarms)))) Play();
        if (!muted && int.TryParse(setting("sound_repeat", "0"), out int minutes) && minutes > 0 && IsVisible &&
            lastSoundAt.HasValue && Stopwatch.GetElapsedTime(lastSoundAt.Value) >= TimeSpan.FromMinutes(minutes) &&
            alarms.Any(x => x.Sound) && SoundAllowed(alarms)) Play();
    }

    private void MarkShown()
    {
        if (shown == null || !IsVisible || WindowState == WindowState.Minimized) return;
        var unseen = items.Where(x => !shownHere.Contains((x.Id, x.AvailableAt))).ToList();
        if (unseen.Count == 0) return;
        try
        {
            shown(unseen, DateTimeOffset.UtcNow);
            foreach (var item in unseen) shownHere.Add((item.Id, item.AvailableAt));
        }
        catch (Exception ex)
        {
            // A history write must never prevent the visible alarm or its sound.
            App.Log(ex);
            error.Text = "Alarm gösterildi; geçmiş kaydı yeniden denenecek.";
        }
    }

    private bool SoundAllowed(List<PendingAlarm> alarms)
    {
        if (setting("sound_enabled", "1") != "1") return false;
        if (setting("quiet_enabled", "0") != "1") return true;
        try
        {
            var start = Ui.ParseTime(setting("quiet_start", "22:00"));
            var end = Ui.ParseTime(setting("quiet_end", "08:00"));
            var time = DateTime.Now.TimeOfDay;
            bool quiet = start == end || (start < end ? time >= start && time < end : time >= start || time < end);
            return !quiet || (setting("critical_override", "0") == "1" && alarms.Any(x => x.Priority == "Kritik" && x.Sound));
        }
        catch (Exception ex) { App.Log(ex); return true; }
    }

    private void Play()
    {
        lastSoundAt = Stopwatch.GetTimestamp();
        try
        {
            StopSound();
            double volume = int.TryParse(setting("volume", "65"), out var value) ? Math.Clamp(value, 0, 100) / 100d : 0.65;
            if (volume == 0) return;
            soundActive = true;
            player.Volume = volume;
            player.Open(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "alarm.wav"), UriKind.Absolute));
            player.Play();
        }
        catch (Exception ex) { App.Log(ex); if (soundActive) FallbackSound(); }
    }

    private static void FallbackSound() { try { SystemSounds.Exclamation.Play(); } catch { } }
    private void StopSound() { soundActive = false; try { player.Stop(); player.Close(); } catch { } }

    private void Act(AlarmAction operation, DateTimeOffset? until, PendingAlarm? target = null)
    {
        if ((target ?? Selected) is not PendingAlarm pending) { error.Text = "Önce bir hatırlatma seç."; return; }
        try
        {
            if (action(pending, operation, until))
            {
                StopSound();
                error.Text = "";
                Update(items.Where(x => x.Id != pending.Id).ToList());
            }
        }
        catch (Exception ex) { error.Text = ex.Message; App.Log(ex); }
    }

    private void Custom()
    {
        var target = Selected;
        if (target == null) return;
        var window = new Window { Owner = this, ShowInTaskbar = false };
        Ui.Window(window, "Özel erteleme", 370, 330);
        window.Topmost = Topmost;
        var panel = Ui.Body("Erteleme zamanı", target.Title);
        var suggested = DateTime.Now.AddMinutes(30);
        var date = Ui.Input(suggested.ToString("dd.MM.yyyy"), 10);
        var time = Ui.Input(suggested.ToString("HH:mm"), 5);
        var message = Ui.Text("", 12, "Bad");
        Ui.Field(panel, "Tarih", date);
        Ui.Field(panel, "Saat", time);
        panel.Children.Add(message);
        panel.Children.Add(Ui.Button("Ertele", () =>
        {
            try
            {
                var until = Schedule.ToUtc(Ui.ParseDate(date.Text).Add(Ui.ParseTime(time.Text)), TimeZoneInfo.Local);
                if (until <= DateTimeOffset.UtcNow) throw new ArgumentException("Gelecekte bir zaman seç.");
                Act(AlarmAction.Snooze, until, target);
                if (error.Text.Length == 0) window.Close();
                else message.Text = error.Text;
            }
            catch (Exception ex) { message.Text = ex.Message; }
        }, true));
        window.Content = Ui.Scroll(panel);
        window.ShowDialog();
    }
}
