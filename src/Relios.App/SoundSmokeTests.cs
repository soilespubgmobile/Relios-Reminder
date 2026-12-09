using Microsoft.Win32;
using Relios.Core;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Relios.App;

/// <summary>Real sound controls and alarm requests with an injected, silent recording player.</summary>
internal static class SoundSmokeTests
{
    internal static void Run(Action<string, bool> check, string dataDirectory, string reportDirectory,Action<string> log)
    {
        string folder = Path.Combine(dataDirectory, "sounds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        VerifyEmbeddedCatalog(check, folder);
        using var store = new Store(Path.Combine(folder, "sounds.db"));
        store.SetSettings(new Dictionary<string, string> { ["auto_backup"] = "0", ["topmost"] = "0" });
        StartupValue? startupBefore=null;
        try{startupBefore=ReadStartupValue();}
        catch(System.Security.SecurityException){log("SKIP Windows startup registry comparison: read access denied by the OS.");}
        catch(UnauthorizedAccessException){log("SKIP Windows startup registry comparison: read access denied by the OS.");}
        InspectSettings(check, store, reportDirectory);
        InspectAlarmRequests(check, store);
        InspectTestAlarmReopen(check, store);
        if(startupBefore!=null)check("Sound settings tests preserve the Windows startup entry", ReadStartupValue() == startupBefore);
        check("Sound controls leave reminder data and database integrity unchanged",
            store.Load().Count == 0 && store.Snapshot().Pending.Count == 0 && store.History().Count == 0 && store.CheckIntegrity() == "ok");
    }

    private static void VerifyEmbeddedCatalog(Action<string, bool> check, string folder)
    {
        var assembly = typeof(AlarmSound).Assembly;
        var resources = assembly.GetManifestResourceNames().Where(x => x.StartsWith("Relios.App.Sounds.", StringComparison.Ordinal) && x.EndsWith(".wav", StringComparison.Ordinal)).ToArray();
        check("Single executable embeds all ten selectable sound resources",
            resources.Length == 10 && AlarmTones.All.Count == 10 && AlarmTones.All.All(x => resources.Contains("Relios.App.Sounds." + x.Id + ".wav", StringComparer.Ordinal)));
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tone in AlarmTones.All)
        {
            string path = AlarmSound.EnsureAvailable(folder, tone.Id);
            byte[] actual = File.ReadAllBytes(path);
            using var resource = assembly.GetManifestResourceStream("Relios.App.Sounds." + tone.Id + ".wav")
                ?? throw new InvalidOperationException("Gömülü ses eksik: " + tone.Id);
            using var memory = new MemoryStream(); resource.CopyTo(memory);
            check("Selectable sound extracts the matching complete PCM resource: " + tone.Id,
                IsPcmWave(actual) && actual.SequenceEqual(memory.ToArray()) &&
                string.Equals(Path.GetDirectoryName(path), Path.Combine(folder, "Cache"), StringComparison.OrdinalIgnoreCase));
            hashes.Add(Convert.ToHexString(SHA256.HashData(actual))); paths.Add(path);
        }
        check("Ten sound choices have distinct payloads and independent cache files", hashes.Count == 10 && paths.Count == 10);
        check("Default sound extraction follows the catalog default",
            AlarmSound.EnsureAvailable(folder) == AlarmSound.EnsureAvailable(folder, AlarmTones.DefaultId));
    }

    private static void InspectSettings(Action<string, bool> check, Store store, string reportDirectory)
    {
        var originalSettings = Preferences.Defaults.ToDictionary(x => x.Key, x => store.Setting(x.Key, x.Value), StringComparer.Ordinal);
        var recording = new PlaybackRecorder();
        SettingsWindow? window = new SettingsWindow(store, recording.Create);
        try
        {
            App.ApplyTheme("Graphite"); Show(window);
            var choice = Named<ComboBox>(window, "AlarmSoundChoice");
            var volume = Named<TextBox>(window, "AlarmVolume");
            var preview = Named<Button>(window, "SoundPreviewButton");
            var status = Named<TextBlock>(window, "SoundPreviewStatus");
            var description = Named<TextBlock>(window, "AlarmSoundDescription");
            var sound = Descendants<CheckBox>(window).Single(x => Equals(x.Content, "Sesli bildirimler"));
            var defaultTone = AlarmTones.All.Single(x => x.Id == AlarmTones.DefaultId);
            check("Sound settings open with ten choices, the gentle default and volume forty",
                choice.Items.Count == 10 && choice.SelectedItem is AlarmTone selected && selected.Id == AlarmTones.DefaultId &&
                volume.Text == "40" && description.Text == defaultTone.Description && recording.Players.Count == 0);
            choice.IsDropDownOpen = true; Pump(); window.UpdateLayout();
            var popup = choice.Template.FindName("PART_Popup", choice) as Popup;
            check("Sound dropdown displays the selected human-readable tone name",
                choice.IsDropDownOpen && popup?.Child is not null && Descendants<TextBlock>(popup.Child).Any(x => x.Text == defaultTone.Name));
            choice.IsDropDownOpen = false; window.UpdateLayout(); Pump();
            AppearanceSmokeTests.Capture(window, Path.Combine(reportDirectory, "settings-sounds.png"));

            var second = AlarmTones.All.First(x => x.Id != AlarmTones.DefaultId);
            var third = AlarmTones.All.Last();
            choice.SelectedItem = second; Pump();
            check("Choosing another tone updates its description without autoplay", description.Text == second.Description && recording.Players.Count == 0);
            Click(preview); Pump();
            check("Preview requests the unsaved selected resource at forty percent gain",
                recording.Requests.Count == 1 && recording.Requests[0] == new PlaybackRequest(AlarmSound.EnsureAvailable(App.DataFolder, second.Id), 0.4) &&
                recording.Last.Active && Equals(preview.Content, "Durdur"));
            check("Preview does not save preferences or create reminders, pending alarms or history",
                UnchangedSettings(store, originalSettings) && store.Load().Count == 0 && store.Snapshot().Pending.Count == 0 && store.History().Count == 0);
            int stops = recording.Last.StopCount;
            Click(preview); Pump();
            check("Preview stop button stops playback and returns to the idle action",
                recording.Last.StopCount > stops && !recording.Last.Active && Equals(preview.Content, "Sesi dinle"));

            Click(preview); Pump();
            int requests = recording.Requests.Count; stops = recording.Last.StopCount;
            choice.SelectedItem = third; Pump();
            check("Changing the selected sound stops the current preview without starting another",
                recording.Requests.Count == requests && recording.Last.StopCount > stops && !recording.Last.Active && description.Text == third.Description);

            Click(preview); Pump(); stops = recording.Last.StopCount;
            volume.Text = "41"; Pump();
            check("Changing preview volume stops the current playback", recording.Last.StopCount > stops && !recording.Last.Active);
            volume.Text = "0"; requests = recording.Requests.Count; Click(preview); Pump();
            check("Zero preview volume remains silent and explains the setting inline",
                recording.Requests.Count == requests && !recording.Last.Active && status.IsVisible && status.Text.Contains('0'));
            volume.Text = "101"; Click(preview); Pump();
            check("Invalid preview volume is rejected inline without a playback request",
                recording.Requests.Count == requests && !recording.Last.Active && status.IsVisible && !string.IsNullOrWhiteSpace(status.Text));

            volume.Text = "40"; Click(preview); Pump(); stops = recording.Last.StopCount;
            sound.IsChecked = false; Pump();
            check("Changing global sound preference stops an active preview", recording.Last.StopCount > stops && !recording.Last.Active);
            sound.IsChecked = true;
            Click(preview); Pump(); recording.Last.SignalEnded(); Pump();
            check("Preview completion restores the idle action without another request", !recording.Last.Active && Equals(preview.Content, "Sesi dinle") && status.IsVisible);
            Click(preview); Pump(); requests = recording.Requests.Count;
            recording.Last.SignalFailed(new IOException("Isolated preview playback failure")); Pump();
            check("Preview playback failure stops the sound and reports an inline error",
                recording.Requests.Count == requests && !recording.Last.Active && Equals(preview.Content, "Sesi dinle") && status.IsVisible && !string.IsNullOrWhiteSpace(status.Text));

            Click(preview); Pump();
            Click(Descendants<Button>(window).Single(x => Equals(x.Content, "Kapat"))); Pump();
            check("Closing settings stops and disposes preview playback and removes callbacks", !window.IsVisible && recording.AllDisposed);
            requests = recording.Requests.Count;
            foreach (var player in recording.Players) { player.SignalEnded(); player.SignalFailed(new IOException("Late isolated preview callback")); }
            Pump();
            check("Closed preview ignores late callbacks and preserves unsaved preferences", recording.Requests.Count == requests && UnchangedSettings(store, originalSettings));
            window = null;

            var saving = new PlaybackRecorder();
            window = new SettingsWindow(store, saving.Create); Show(window);
            choice = Named<ComboBox>(window, "AlarmSoundChoice"); volume = Named<TextBox>(window, "AlarmVolume");
            check("Reopening after preview restores the unchanged saved sound and volume", choice.SelectedValue is string id && id == AlarmTones.DefaultId && volume.Text == "40");
            choice.SelectedItem = second; volume.Text = "31";
            Click(Named<Button>(window, "SoundPreviewButton")); Pump();
            Click(Descendants<Button>(window).Single(x => Equals(x.Content, "Kaydet"))); Pump();
            check("Settings save commits the selected sound and edited volume and disposes playback",
                !window.IsVisible && store.Setting("alarm_sound", AlarmTones.DefaultId) == second.Id && store.Setting("volume", "40") == "31" && saving.AllDisposed);
            window = null;

            var reopened = new PlaybackRecorder();
            window = new SettingsWindow(store, reopened.Create); Show(window);
            check("Saved sound and volume are restored when settings reopen",
                Named<ComboBox>(window, "AlarmSoundChoice").SelectedValue is string savedId && savedId == second.Id &&
                Named<TextBox>(window, "AlarmVolume").Text == "31" && reopened.Players.Count == 0);
            Click(Descendants<Button>(window).Single(x => Equals(x.Content, "Kapat"))); window = null;
        }
        finally { window?.Close(); }
    }

    private static void InspectAlarmRequests(Action<string, bool> check, Store store)
    {
        string tone = AlarmTones.All.Last().Id;
        store.SetSettings(new Dictionary<string, string> { ["alarm_sound"] = tone, ["volume"] = "40", ["sound_enabled"] = "1", ["quiet_enabled"] = "0", ["sound_repeat"] = "0" });
        var pending = new PendingAlarm(-80, -80, "Seçilen alarm sesi sınaması", "", "Test", "Normal", DateTime.Now, DateTimeOffset.UtcNow, true, false);
        var recording = new PlaybackRecorder();
        var alarm = new AlarmWindow((_, _, _) => true, store.Setting, soundPlaybackFactory: recording.Create);
        try
        {
            alarm.Update(new List<PendingAlarm> { pending }); alarm.UpdateLayout(); Pump();
            check("Actual alarm window requests the configured tone at forty percent gain",
                alarm.IsVisible && recording.Requests.Count == 1 && recording.Requests[0] == new PlaybackRequest(AlarmSound.EnsureAvailable(App.DataFolder, tone), 0.4));
            Click(alarm.more); Pump();
            Click(Descendants<Button>(alarm).Single(x => Equals(x.Content, "Sesi sustur"))); Pump();
            int requests = recording.Requests.Count;
            alarm.Update(new List<PendingAlarm> { pending }); Pump();
            check("Muted alarm stops its player and does not replay the same pending alarm", alarm.IsMuted && !recording.Last.Active && recording.Requests.Count == requests);
        }
        finally { alarm.CloseForExit(); }
        check("Alarm close disposes playback and removes its event handlers", recording.AllDisposed);

        foreach (var blocked in new[] { (Volume: "0", Enabled: "1", Name: "Zero-volume alarm"), (Volume: "40", Enabled: "0", Name: "Globally disabled alarm sound") })
        {
            store.SetSettings(new Dictionary<string, string> { ["volume"] = blocked.Volume, ["sound_enabled"] = blocked.Enabled });
            var silent = new PlaybackRecorder();
            alarm = new AlarmWindow((_, _, _) => true, store.Setting, soundPlaybackFactory: silent.Create);
            try
            {
                alarm.Update(new List<PendingAlarm> { pending }); alarm.UpdateLayout(); Pump();
                check(blocked.Name + " keeps the visual reminder without any playback request", alarm.IsVisible && silent.Requests.Count == 0);
            }
            finally { alarm.CloseForExit(); }
        }

        store.SetSettings(new Dictionary<string, string> { ["volume"] = "40", ["sound_enabled"] = "1" });
        var failed = new PlaybackRecorder();
        alarm = new AlarmWindow((_, _, _) => true, store.Setting, soundPlaybackFactory: failed.Create);
        try
        {
            alarm.Update(new List<PendingAlarm> { pending }); Pump();
            failed.Last.SignalFailed(new IOException("Isolated alarm playback failure")); Pump();
            var message = Named<TextBlock>(alarm, "AlarmAudioError");
            check("Alarm playback failure keeps the reminder visible with an inline error",
                alarm.IsVisible && message.IsVisible && !string.IsNullOrWhiteSpace(message.Text) && failed.Requests.Count == 1 && !failed.Last.Active);
        }
        finally { alarm.CloseForExit(); }
    }

    private static void InspectTestAlarmReopen(Action<string, bool> check, Store store)
    {
        store.SetSettings(new Dictionary<string,string> { ["sound_enabled"]="1", ["volume"]="36", ["quiet_enabled"]="0" });
        var recording = new PlaybackRecorder();
        var main = new MainWindow(store, enableServices: false);
        try
        {
            Show(main);
            var command = Descendants<Button>(main).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Test alarmı");
            main.OpenTestAlarm(recording.Create); Pump();
            var demo = Application.Current.Windows.OfType<AlarmWindow>().Single(w => w.IsVisible && w.headline.Text == "Test alarmı");
            var expected = new PlaybackRequest(AlarmSound.EnsureAvailable(App.DataFolder, store.Setting("alarm_sound", AlarmTones.DefaultId)), 0.36);
            Click(demo.dismiss); Pump();
            check("Dismissed test alarm stops playback after one audition", !demo.IsVisible && !recording.Last.Active && recording.Requests.SequenceEqual(new[]{expected}));
            Click(command); Pump();
            check("Test alarm button replays the configured sound exactly once after dismissal", demo.IsVisible && recording.Requests.SequenceEqual(new[]{expected,expected}));
            Click(command); Pump();
            check("Bringing an already visible test alarm forward does not duplicate playback", recording.Requests.Count == 2);
            Click(demo.dismiss); Pump();
            store.SetSettings(new Dictionary<string,string> { ["sound_enabled"]="0" });
            Click(command); Pump();
            check("Reopening the test alarm respects the user's disabled sound", demo.IsVisible && recording.Requests.Count == 2);
        }
        finally { main.CloseForSmoke(); }
    }

    private static bool UnchangedSettings(Store store, Dictionary<string, string> expected) => expected.All(x => store.Setting(x.Key, Preferences.Defaults[x.Key]) == x.Value);

    private static bool IsPcmWave(byte[] data)
    {
        if (data.Length < 44 || Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "WAVE" ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)) + 8L != data.Length) return false;
        int alignment = 0; uint sampleRate = 0; long samplesSize = 0;
        for (int offset = 12; offset + 8 <= data.Length;)
        {
            string type = Encoding.ASCII.GetString(data, offset, 4);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4, 4));
            if (length > int.MaxValue || offset + 8L + length > data.Length) return false;
            int start = offset + 8;
            if (type == "fmt ")
            {
                if (length < 16 || BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start, 2)) != 1) return false;
                int channels = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 2, 2));
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 4, 4));
                uint bytesPerSecond = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 8, 4));
                alignment = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 12, 2));
                int bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 14, 2));
                if (channels is < 1 or > 2 || bits != 16 || alignment != channels * 2 || sampleRate is < 8000 or > 96000 || bytesPerSecond != sampleRate * alignment) return false;
            }
            if (type == "data") samplesSize += length;
            offset = start + (int)length + (int)(length & 1);
        }
        return alignment > 0 && sampleRate > 0 && samplesSize > 0 && samplesSize % alignment == 0 && samplesSize / (double)(sampleRate * alignment) <= 10;
    }

    private sealed record StartupValue(bool Exists, RegistryValueKind Kind, string? Value);
    private static StartupValue ReadStartupValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        const string name = "ReliosReminder";
        if (key is null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return new StartupValue(false, RegistryValueKind.Unknown, null);
        object? raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        string? value = raw switch { byte[] bytes => Convert.ToHexString(bytes), string[] values => string.Join('\0', values), _ => raw?.ToString() };
        return new StartupValue(true, key.GetValueKind(name), value);
    }

    private sealed record PlaybackRequest(string Path, double Volume);
    private sealed class PlaybackRecorder
    {
        internal List<RecordingPlayback> Players { get; } = new();
        internal List<PlaybackRequest> Requests => Players.SelectMany(x => x.Requests).ToList();
        internal RecordingPlayback Last => Players.Last();
        internal bool AllDisposed => Players.Count > 0 && Players.All(x => x.DisposeCount == 1 && !x.Active && x.CallbackCount == 0);
        internal IAlarmSoundPlayback Create() { var player = new RecordingPlayback(); Players.Add(player); return player; }
    }
    private sealed class RecordingPlayback : IAlarmSoundPlayback
    {
        private Action<Exception>? failed;
        private Action? ended;
        internal List<PlaybackRequest> Requests { get; } = new();
        internal bool Active { get; private set; }
        internal int StopCount { get; private set; }
        internal int DisposeCount { get; private set; }
        internal int CallbackCount => (failed?.GetInvocationList().Length ?? 0) + (ended?.GetInvocationList().Length ?? 0);
        public event Action<Exception>? Failed { add => failed += value; remove => failed -= value; }
        public event Action? Ended { add => ended += value; remove => ended -= value; }
        public void Play(string path, double volume)
        {
            ObjectDisposedException.ThrowIf(DisposeCount > 0, this);
            Requests.Add(new PlaybackRequest(path, volume)); Active = volume > 0;
        }
        public void Stop() { ObjectDisposedException.ThrowIf(DisposeCount > 0, this); StopCount++; Active = false; }
        public void Dispose() { DisposeCount++; Active = false; }
        internal void SignalEnded() { Active = false; ended?.Invoke(); }
        internal void SignalFailed(Exception error) { Active = false; failed?.Invoke(error); }
    }

    private static T Named<T>(DependencyObject window, string name) where T : FrameworkElement => Descendants<T>(window).Single(x => x.Name == name);
    private static void Click(Button button) { button.BringIntoView(); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    private static void Show(Window window) { window.Show(); window.UpdateLayout(); Pump(); }
    private static void Pump() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
