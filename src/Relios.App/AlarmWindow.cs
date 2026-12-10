using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Relios.Core;

namespace Relios.App;

internal sealed partial class AlarmWindow : Window
{
    private const double CornerMargin = 12;
    private const double CardWidth = 380;
    private bool pinnedToCorner;
    private readonly Func<PendingAlarm, AlarmAction, DateTimeOffset?, bool> action;
    private readonly Func<string, string, string> setting;
    private readonly Func<IAlarmSoundPlayback> soundPlaybackFactory;
    private readonly Action<IReadOnlyList<PendingAlarm>, DateTimeOffset>? shown;
    private readonly Button? linkedButton;
    private readonly Button skipButton;
    private IAlarmSoundPlayback? playback;
    private readonly HashSet<(long Id, DateTimeOffset Available)> shownHere = new();
    private List<PendingAlarm> items = new();
    private long? hiddenAt, lastSoundAt, lastCompletionAt;
    private bool ending, muted, soundActive;

    private readonly Func<bool>? canUndo;
    internal AlarmWindow(Func<PendingAlarm, AlarmAction, DateTimeOffset?, bool> action,
        Func<string, string, string> setting,
        Action<IReadOnlyList<PendingAlarm>, DateTimeOffset>? shown = null,
        Func<IAlarmSoundPlayback>? soundPlaybackFactory = null,Action<long>? openLinked=null,Action? undo=null,Func<bool>? canUndo=null)
    {
        this.canUndo=canUndo;
        this.action = action;
        this.setting = setting;
        this.shown = shown;
        this.soundPlaybackFactory = soundPlaybackFactory ?? (() => new AlarmSoundPlayback());
        InitializeComponent();
        dismiss.Click += (_, _) => Close();
        done.Click += (_, _) => Act(AlarmAction.Complete, null);
        snooze.Click += (_, _) => SnoozeMinutes(5);
        more.Click += (_, _) => SetExpanded(extraActions.Visibility != Visibility.Visible);
        foreach (var minutes in new[] { 10, 15, 30, 60 })
            AddExtra(minutes == 60 ? "1 saat" : $"{minutes} dk", () => SnoozeMinutes(minutes));
        AddExtra("Özel zaman", Custom);
        AddExtra("Sesi sustur", () => { muted = true; StopSound(); });
        skipButton = AddExtra("Bu tekrarı atla", () => Act(AlarmAction.Skip, null));
        if (openLinked != null)
            linkedButton = AddExtra("Bağlı notu aç", () => { if (Selected is {} p) openLinked(p.ReminderId); });
        if (undo != null) undoButton.Click += (_, _) => undo();
        list.SelectionChanged += (_, _) => ShowSelected();
        SizeChanged += (_, _) =>
        {
            if (!IsVisible || WindowState != WindowState.Normal) return;
            var area = SystemParameters.WorkArea;
            var bottom = area.Bottom - ActualHeight - CornerMargin;
            if (pinnedToCorner) Top = bottom;
            else if (Top > bottom) Top = Math.Max(area.Top, bottom);
        };
        Closing += OnClosing;
        Closed += (_, _) => DisposePlayback();
        StateChanged += (_, _) => MarkShown();
    }

    internal bool IsMuted => muted;
    private sealed record AlarmRow(PendingAlarm Item, string Label);
    private PendingAlarm? Selected => (list.SelectedItem as AlarmRow)?.Item;
    private static DateTime DisplayTime(PendingAlarm alarm) =>
        alarm.Moved || alarm.Snoozed ? alarm.AvailableAt.LocalDateTime : alarm.ScheduledWall;

    private Button AddExtra(string title, Action clicked)
    {
        var button = Ui.Button(title, clicked);
        button.Margin = new Thickness(0, 0, 5, 4);
        button.SetResourceReference(StyleProperty, "CardAction");
        extraActions.Children.Add(button);
        return button;
    }

    private void SnoozeMinutes(int minutes) => Act(AlarmAction.Snooze, DateTimeOffset.UtcNow.AddMinutes(minutes));

    private void SetExpanded(bool expand)
    {
        extraActions.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        more.Content = expand ? "Daha az" : "Diğer";
        UpdateUndo();
    }

    private void UpdateUndo()
    {
        undoButton.Visibility = canUndo?.Invoke() == true && (items.Count == 0 || extraActions.IsVisible)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowSelected()
    {
        var alarm = Selected;
        if (alarm == null) return;
        headline.Text = alarm.Title;
        headline.ToolTip = alarm.Title;
        var at = DisplayTime(alarm);
        var fields = new List<string> { at.ToString("dd MMM HH:mm", Ui.Tr) };
        if (!string.IsNullOrWhiteSpace(alarm.Category)) fields.Add(alarm.Category);
        if (alarm.Priority != "Normal") fields.Add(alarm.Priority);
        if (alarm.LeadDays > 0) fields.Add($"{alarm.LeadDays} gün önceden");
        else if (alarm.Snoozed) fields.Add("Ertelendi");
        else if (alarm.Moved) fields.Add("Taşındı");
        metadata.Text = string.Join(" · ", fields);
        metadata.ToolTip = metadata.Text;
        metadata.Visibility = Visibility.Visible;
        detail.Text = alarm.Notes;
        detail.ToolTip = alarm.Notes;
        detail.Visibility = string.IsNullOrWhiteSpace(alarm.Notes) ? Visibility.Collapsed : Visibility.Visible;
        bell.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, alarm.Priority == "Kritik" ? "Warn" : "Accent");
        done.Content = alarm.LeadDays > 0 ? "Ön uyarıyı kapat" : "Tamamla";
        skipButton.Visibility = alarm.LeadDays > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (linkedButton != null) linkedButton.IsEnabled = alarm.LinkedNote.HasValue;
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var before = new Point(Left, Top);
        DragMove();
        if (new Point(Left, Top) != before) pinnedToCorner = false;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (ending) return;
        e.Cancel = true;
        Hide();
        SetExpanded(false);
        StopSound();
        hiddenAt = Stopwatch.GetTimestamp();
    }

    internal void CloseForExit() { ending = true; StopSound(); Close(); }

    internal void ShowTestAlarm()
    {
        if (!IsVisible)
        {
            // A hidden demo is a finished audition. Start a new one through the normal sound policy.
            if (items.Count != 0) Update([]);
            var now = DateTimeOffset.Now;
            Update([new PendingAlarm(-1, -1, "Test alarmı",
                "Bu bir testtir; hatırlatma veya geçmiş kaydı oluşturmaz.", "Test", "Normal",
                now.LocalDateTime, now, true, false)]);
        }
        Reveal();
    }

    private void ShowInCorner()
    {
        if (IsVisible) return;
        var area = SystemParameters.WorkArea;
        WindowState = WindowState.Normal;
        pinnedToCorner = true;
        Width = Math.Min(CardWidth, Math.Max(1, area.Width - 2 * CornerMargin));
        MaxHeight = Math.Max(1, area.Height - 2 * CornerMargin);
        var card = (FrameworkElement)Content;
        card.Measure(new Size(Width, MaxHeight));
        Left = area.Right - Width - CornerMargin;
        Top = area.Bottom - card.DesiredSize.Height - CornerMargin;
        Show();
    }

    internal void Reveal()
    {
        hiddenAt = null;
        if (items.Count == 0) return;
        ShowInCorner();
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
                .Select(x => new AlarmRow(x, $"{(x.LeadDays>0?$"Ön uyarı ({x.LeadDays} gün) · ":x.Moved?"Taşındı · ":"")}{DisplayTime(x):dd.MM HH:mm}  ·  {x.Title}  ·  {x.Priority}" + (x.Snoozed ? " · Ertelendi" : ""))).ToList();
            list.Visibility = rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            primaryActions.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count == 0 || !IsVisible) SetExpanded(false);
            list.ItemsSource = rows;
            list.SelectedItem = rows.FirstOrDefault(x => x.Item.Id == selected) ?? rows.FirstOrDefault();
            if (fresh) hiddenAt = null;
            if (freshAudible) muted = false;
        }
        int late = alarms.Count(x => now - x.AvailableAt >= TimeSpan.FromMinutes(1));
        header.Text = alarms.Count > 1 ? $"{alarms.Count} hatırlatma" + (late > 0 ? $" · {late} gecikmiş" : "")
            : late > 0 ? "gecikmiş" : "şimdi";
        UpdateUndo();
        if (alarms.Count == 0)
        {
            bool offerUndo=lastCompletionAt is long stamp && canUndo?.Invoke()==true && Stopwatch.GetElapsedTime(stamp)<TimeSpan.FromSeconds(15);
            if (offerUndo)
            {
                headline.Text = "Hatırlatma tamamlandı";
                headline.ToolTip = null;
                metadata.Visibility = detail.Visibility = Visibility.Collapsed;
                header.Text = "şimdi";
            }
            else if (IsVisible) Hide();
            StopSound();
            muted = false;
            AlarmAudioError.Visibility = Visibility.Collapsed;
            return;
        }
        Topmost = setting("topmost", "1") == "1";
        bool showAgain = !IsVisible && (hiddenAt == null || Stopwatch.GetElapsedTime(hiddenAt.Value) >= TimeSpan.FromMinutes(1));
        if (showAgain) ShowInCorner();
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
            AlarmAudioError.Visibility = Visibility.Collapsed;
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
        AlarmAudioError.Text = "Ses çalınamadı. Hatırlatma açık; ses çıkışını kontrol et.";
        AlarmAudioError.Visibility = Visibility.Visible;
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
                if(operation==AlarmAction.Complete&&pending.LeadDays==0)lastCompletionAt=Stopwatch.GetTimestamp();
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
