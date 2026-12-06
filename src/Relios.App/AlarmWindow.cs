using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Relios.Core;

namespace Relios.App;

internal sealed class AlarmWindow : Window
{
    private readonly Func<PendingAlarm, AlarmAction, DateTimeOffset?, bool> action;
    private readonly Func<string, string, string> setting;
    private readonly Func<IAlarmSoundPlayback> soundPlaybackFactory;
    private readonly Action<IReadOnlyList<PendingAlarm>, DateTimeOffset>? shown;
    private readonly ListBox list;
    private readonly TextBlock header, detail, error, audioError;
    private IAlarmSoundPlayback? playback;
    private readonly HashSet<(long Id, DateTimeOffset Available)> shownHere = new();
    private List<PendingAlarm> items = new();
    private long? hiddenAt, lastSoundAt;
    private bool ending, muted, soundActive;

    internal AlarmWindow(Func<PendingAlarm, AlarmAction, DateTimeOffset?, bool> action,
        Func<string, string, string> setting,
        Action<IReadOnlyList<PendingAlarm>, DateTimeOffset>? shown = null,
        Func<IAlarmSoundPlayback>? soundPlaybackFactory = null)
    {
        this.action = action;
        this.setting = setting;
        this.shown = shown;
        this.soundPlaybackFactory = soundPlaybackFactory ?? (() => new AlarmSoundPlayback());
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
        audioError = Ui.Text("", 12, "Bad");
        audioError.Name = "AlarmAudioError";
        audioError.Visibility = Visibility.Collapsed;
        var messages = new StackPanel();
        messages.Children.Add(error);
        messages.Children.Add(audioError);
        Grid.SetRow(messages, 4);
        root.Children.Add(messages);
        Content = root;
        list.SelectionChanged += (_, _) => detail.Text = Selected?.Notes ?? "";
        Closing += OnClosing;
        Closed += (_, _) => DisposePlayback();
        StateChanged += (_, _) => MarkShown();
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
            audioError.Visibility = Visibility.Collapsed;
            return;
        }
        Topmost = setting("topmost", "1") == "1";
        bool showAgain = !IsVisible && (hiddenAt == null || Stopwatch.GetElapsedTime(hiddenAt.Value) >= TimeSpan.FromMinutes(1));
        if (showAgain) Show();
        MarkShown();
        if (soundActive && !SoundAllowed(alarms)) StopSound();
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

    private bool SoundAllowed(List<PendingAlarm> alarms) => alarms.Any(x => x.Sound) &&
        AlarmAudioPolicy.SoundAllowed(setting, TimeOnly.FromDateTime(DateTime.Now),
            alarms.Any(x => x.Priority == "Kritik" && x.Sound));

    private void Play()
    {
        lastSoundAt = Stopwatch.GetTimestamp();
        try
        {
            StopSound();
            double volume = AlarmAudioPolicy.PlaybackVolume(setting);
            if (volume == 0) return;
            audioError.Visibility = Visibility.Collapsed;
            string path = AlarmSound.EnsureAvailable(App.DataFolder, setting("alarm_sound", AlarmTones.DefaultId));
            EnsurePlayback();
            soundActive = true;
            playback!.Play(path, volume);
        }
        catch (Exception ex) { ReportSoundFailure(ex); }
    }

    private void EnsurePlayback()
    {
        if (playback != null) return;
        playback = soundPlaybackFactory() ?? throw new InvalidOperationException("Ses çalar oluşturulamadı.");
        playback.Failed += PlaybackFailed;
        playback.Ended += PlaybackEnded;
    }

    private void PlaybackFailed(Exception ex)
    {
        if (soundActive && !muted && !ending) ReportSoundFailure(ex);
    }

    private void PlaybackEnded() => StopSound();

    private void ReportSoundFailure(Exception ex)
    {
        StopSound();
        App.Log(ex);
        if (ending || muted || !IsVisible) return;
        audioError.Text = "Ses çalınamadı. Hatırlatma açık; ses çıkışını kontrol et.";
        audioError.Visibility = Visibility.Visible;
    }

    private void StopSound()
    {
        soundActive = false;
        try { playback?.Stop(); }
        catch (Exception ex) { App.Log(ex); }
    }

    private void DisposePlayback()
    {
        StopSound();
        var previous = playback;
        playback = null;
        if (previous == null) return;
        previous.Failed -= PlaybackFailed;
        previous.Ended -= PlaybackEnded;
        try { previous.Dispose(); }
        catch (Exception ex) { App.Log(ex); }
    }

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
