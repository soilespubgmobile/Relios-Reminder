using Microsoft.Data.Sqlite;
using Relios.Core;

internal static class AlarmAudioTests
{
    internal static void Run(Action<string, Action> check, string temp)
    {
        void WithStore(Action<Store, string> test)
        {
            string folder = Path.Combine(temp, "audio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            using var store = new Store(Path.Combine(folder, "reminders.db"));
            test(store, folder);
        }

        check("Alarm catalog has ten unique immutable choices and the gentle default first", () =>
        {
            var tones = AlarmTones.All;
            Assert(tones.Count == 10 && tones.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == 10, "ten distinct identifiers");
            Assert(tones.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == 10 && tones.All(x => !string.IsNullOrWhiteSpace(x.Description)), "clear distinct names and descriptions");
            Assert(AlarmTones.DefaultId == "gentle-tone" && tones[0].Id == AlarmTones.DefaultId && tones[0].Name == "Yumuşak Tını", "gentle tone is the default");
            Assert(tones.All(x => AlarmTones.IsKnown(x.Id) && Preferences.IsValid("alarm_sound", x.Id)), "every bundled choice is accepted");
            Reject<NotSupportedException>(() => ((IList<AlarmTone>)tones)[0] = new AlarmTone("changed", "Changed", "Changed"));
            Assert(tones[0].Id == AlarmTones.DefaultId, "consumers cannot mutate the catalog");
        });
        check("Unknown or path-like sound identifiers resolve only to the bundled default", () =>
        {
            string?[] unknown = { null, "", " ", "unknown", "soft-bell", "GENTLE-TONE", "gentle-tone ", "../tone", @"..\tone", @"C:\custom.wav", "warm-keys.wav" };
            foreach (var id in unknown)
            {
                Assert(!AlarmTones.IsKnown(id) && !Preferences.IsValid("alarm_sound", id), "unknown identifiers are not selectable: " + id);
                Assert(AlarmTones.ResolveId(id) == AlarmTones.DefaultId, "unknown identifier uses the safe catalog default: " + id);
            }
            foreach (var tone in AlarmTones.All) Assert(AlarmTones.ResolveId(tone.Id) == tone.Id, "known identifier remains unchanged");
        });
        check("New settings use forty percent volume and the gentle tone without inserting preferences", () => WithStore((store, _) =>
        {
            Assert(Preferences.Defaults["volume"] == "40" && AlarmAudioPolicy.DefaultVolume == 40, "one default volume");
            Assert(Preferences.Defaults["alarm_sound"] == AlarmTones.DefaultId, "catalog and preference default agree");
            Assert(store.Setting("volume", "65") == "40" && store.Setting("alarm_sound", "unknown") == AlarmTones.DefaultId, "central defaults override caller legacy fallbacks");
            Assert(RawValue(store.DatabasePath, "volume") is null && RawValue(store.DatabasePath, "alarm_sound") is null, "reads do not rewrite a database");
            Assert(AlarmAudioPolicy.PlaybackVolume(store.Setting) == 0.4, "player receives forty percent");
        }));
        check("Every sound selection survives reopen while an existing saved volume remains unchanged", () => WithStore((store, _) =>
        {
            store.SetSetting("volume", "65");
            foreach (var tone in AlarmTones.All)
            {
                store.SetSetting("alarm_sound", tone.Id);
                using var reopened = new Store(store.DatabasePath);
                Assert(reopened.Setting("alarm_sound", "") == tone.Id, "selected tone survives reopening: " + tone.Id);
                Assert(reopened.Setting("volume", "40") == "65" && AlarmAudioPolicy.PlaybackVolume(reopened.Setting) == 0.65, "saved sixty-five percent is preserved");
            }
        }));
        check("Invalid persisted tone resolves safely across reopen and a canonical save persists", () => WithStore((store, _) =>
        {
            Execute(store.DatabasePath, "INSERT INTO settings(key,value) VALUES('alarm_sound','missing-old-tone');");
            Assert(store.Setting("alarm_sound", "another-unknown-tone") == AlarmTones.DefaultId, "invalid stored value resolves to the catalog default");
            using (var reopened = new Store(store.DatabasePath))
            {
                Assert(reopened.Setting("alarm_sound", "") == AlarmTones.DefaultId, "fallback is stable after reopen");
                Assert(RawValue(store.DatabasePath, "alarm_sound") == "missing-old-tone", "fallback read does not modify stored data");
                reopened.SetSetting("alarm_sound", reopened.Setting("alarm_sound", AlarmTones.DefaultId));
            }
            using var verified = new Store(store.DatabasePath);
            Assert(verified.Setting("alarm_sound", "") == AlarmTones.DefaultId && RawValue(store.DatabasePath, "alarm_sound") == AlarmTones.DefaultId, "explicit save persists the resolved identifier");
        }));
        check("An invalid sound rejects an entire settings save without partial volume or theme changes", () => WithStore((store, _) =>
        {
            store.SetSettings(new Dictionary<string, string> { ["theme"] = "Midnight", ["volume"] = "27", ["alarm_sound"] = "warm-chord" });
            Reject<ArgumentException>(() => store.SetSettings(new Dictionary<string, string>
            {
                ["theme"] = "Soft Slate", ["volume"] = "80", ["alarm_sound"] = "../external.wav"
            }));
            Assert(store.Setting("theme", "") == "Midnight" && store.Setting("volume", "") == "27" && store.Setting("alarm_sound", "") == "warm-chord", "all prior settings remain");
            Reject<ArgumentException>(() => store.SetSetting("alarm_sound", ""));
            Assert(store.Setting("alarm_sound", "") == "warm-chord", "empty direct save is rejected too");
        }));
        check("Preference reset restores gentle forty-percent audio while preserving reminders notes and pending alarms", () => WithStore((store, _) =>
        {
            var when = new DateTime(2026, 12, 7, 9, 0, 0);
            var reminder = new Reminder { Title = "Korunacak hatırlatma", Anchor = when, Due = when };
            long id = store.Save(reminder);
            var note = store.SaveNote(new Note { Title = "Korunacak not", Content = "Bu içerik değişmemeli." });
            store.GenerateDue(new DateTimeOffset(when, TimeSpan.Zero), TimeZoneInfo.Utc);
            store.SetSettings(new Dictionary<string, string>
            {
                ["alarm_sound"] = "two-notes", ["volume"] = "93", ["sound_enabled"] = "0", ["quiet_enabled"] = "1", ["critical_override"] = "1"
            });
            store.ResetPreferences();
            foreach (var pair in Preferences.Defaults) Assert(store.Setting(pair.Key, "") == pair.Value, "reset restores " + pair.Key);
            Assert(store.Get(id)?.Title == reminder.Title && store.GetNote(note.Id) == note && store.Snapshot().Pending.Count == 1, "reset leaves user content and pending alarms intact");
            using var reopened = new Store(store.DatabasePath);
            Assert(reopened.Setting("volume", "") == "40" && reopened.Setting("alarm_sound", "") == AlarmTones.DefaultId, "reset audio preferences persist");
        }));
        check("A database failure during preference reset rolls all audio and theme writes back", () => WithStore((store, _) =>
        {
            store.SetSettings(new Dictionary<string, string>
            {
                ["theme"] = "Midnight", ["volume"] = "65", ["alarm_sound"] = "warm-keys", ["sound_enabled"] = "0"
            });
            Execute(store.DatabasePath, """
                CREATE TRIGGER reject_audio_reset BEFORE UPDATE ON settings
                WHEN NEW.key='volume' BEGIN SELECT RAISE(ABORT,'audio reset test failure'); END;
                """);
            Reject<SqliteException>(() => store.ResetPreferences());
            Assert(store.Setting("theme", "") == "Midnight" && store.Setting("sound_enabled", "") == "0", "earlier writes were rolled back");
            Assert(store.Setting("volume", "") == "65" && store.Setting("alarm_sound", "") == "warm-keys", "original audio choice remains complete");
            Assert(store.CheckIntegrity() == "ok", "failed reset keeps a usable database");
        }));
        check("Full backup and restore roundtrip retains sound volume and quiet-hour preferences", () => WithStore((store, folder) =>
        {
            var expected = new Dictionary<string, string>
            {
                ["alarm_sound"] = "warm-chord", ["volume"] = "27", ["sound_enabled"] = "1", ["quiet_enabled"] = "1",
                ["quiet_start"] = "21:15", ["quiet_end"] = "07:45", ["critical_override"] = "1"
            };
            store.SetSettings(expected);
            string backup = Path.Combine(folder, "snapshot.db"), active = Path.Combine(folder, "restored.db");
            store.Backup(backup);
            using (var prior = new Store(active)) prior.SetSettings(new Dictionary<string, string> { ["alarm_sound"] = "two-notes", ["volume"] = "65" });
            using var prepared = Recovery.Prepare(backup, active, new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
            var result = Recovery.Apply(prepared, active);
            using var restored = new Store(active);
            foreach (var pair in expected) Assert(restored.Setting(pair.Key, "") == pair.Value, "restored " + pair.Key);
            using var previous = new Store(result.PreviousBackupPath);
            Assert(previous.Setting("alarm_sound", "") == "two-notes" && previous.Setting("volume", "") == "65", "rollback copy retains previous audio settings");
            Assert(restored.CheckIntegrity() == "ok" && AlarmAudioPolicy.PlaybackVolume(restored.Setting) == 0.27, "restored audio is usable");
        }));

        check("Playback volume is bounded and malformed values use forty percent", () =>
        {
            var cases = new (string? Input, int Expected)[]
            {
                (null, 40), ("", 40), ("bad", 40), ("40.5", 40), ("NaN", 40), ("2147483648", 40),
                ("-100", 0), ("-1", 0), ("0", 0), ("1", 1), ("40", 40), ("65", 65), ("100", 100), ("101", 100), ("2147483647", 100)
            };
            foreach (var item in cases)
            {
                Assert(AlarmAudioPolicy.ResolveVolume(item.Input) == item.Expected, "volume input " + item.Input);
                var setting = Settings(("volume", item.Input ?? ""));
                double actual = AlarmAudioPolicy.PlaybackVolume(setting);
                Assert(actual == item.Expected / 100d && actual is >= 0 and <= 1, "player volume stays between zero and one");
            }
            foreach (string invalid in new[] { "-1", "101", "40.5", "bad" }) Assert(!Preferences.IsValid("volume", invalid), "out-of-range settings are rejected before save");
            Assert(Preferences.IsValid("volume", "0") && Preferences.IsValid("volume", "100"), "valid endpoints are accepted");
        });
        check("Same-day quiet hours include the start and exclude the end exactly", () =>
        {
            var start = new TimeOnly(9, 0); var end = new TimeOnly(17, 0);
            var cases = new (TimeOnly Time, bool Quiet)[]
            {
                (start.Add(TimeSpan.FromTicks(-1)), false), (start, true), (new(12, 0), true),
                (end.Add(TimeSpan.FromTicks(-1)), true), (end, false), (TimeOnly.MaxValue, false)
            };
            foreach (var item in cases) Assert(AlarmAudioPolicy.IsQuietTime(item.Time, start, end) == item.Quiet, "same-day boundary " + item.Time);
        });
        check("Overnight quiet hours handle midnight and both edges without a date dependency", () =>
        {
            var start = new TimeOnly(22, 0); var end = new TimeOnly(8, 0);
            var cases = new (TimeOnly Time, bool Quiet)[]
            {
                (start.Add(TimeSpan.FromTicks(-1)), false), (start, true), (TimeOnly.MaxValue, true),
                (TimeOnly.MinValue, true), (end.Add(TimeSpan.FromTicks(-1)), true), (end, false), (new(12, 0), false)
            };
            foreach (var item in cases) Assert(AlarmAudioPolicy.IsQuietTime(item.Time, start, end) == item.Quiet, "overnight boundary " + item.Time);
        });
        check("Identical quiet-hour boundaries suppress ordinary audio throughout the entire day", () =>
        {
            var settings = Settings(("quiet_enabled", "1"), ("quiet_start", "14:37"), ("quiet_end", "14:37"));
            var boundary = new TimeOnly(14, 37);
            for (int hour = 0; hour < 24; hour++)
            {
                var time = new TimeOnly(hour, 0);
                Assert(AlarmAudioPolicy.IsQuietTime(time, boundary, boundary) && !AlarmAudioPolicy.SoundAllowed(settings, time, false), "full-day quiet at hour " + hour);
            }
            Assert(AlarmAudioPolicy.IsQuietTime(boundary, boundary, boundary), "equal boundary itself is quiet");
        });
        check("Quiet-hour policy observes configured daytime and overnight boundaries", () =>
        {
            var daytime = Settings(("quiet_enabled", "1"), ("quiet_start", "09:00"), ("quiet_end", "17:00"));
            var overnight = Settings(("quiet_enabled", "1"), ("quiet_start", "22:00"), ("quiet_end", "08:00"));
            Assert(AlarmAudioPolicy.SoundAllowed(daytime, new(8, 59), false), "daytime: before start is audible");
            Assert(!AlarmAudioPolicy.SoundAllowed(daytime, new(9, 0), false) && AlarmAudioPolicy.SoundAllowed(daytime, new(17, 0), false), "daytime: exact start/end respected");
            Assert(!AlarmAudioPolicy.SoundAllowed(overnight, new(22, 0), false) && !AlarmAudioPolicy.SoundAllowed(overnight, new(0, 0), false), "overnight: start and midnight are quiet");
            Assert(AlarmAudioPolicy.SoundAllowed(overnight, new(8, 0), false), "overnight: exact end is audible");
        });
        check("Critical override applies only to audible critical reminders during quiet hours", () =>
        {
            var enabled = Settings(("quiet_enabled", "1"), ("critical_override", "1"));
            var disabled = Settings(("quiet_enabled", "1"), ("critical_override", "0"));
            Assert(AlarmAudioPolicy.SoundAllowed(enabled, new(23, 0), true), "explicit override permits an audible critical alarm");
            Assert(!AlarmAudioPolicy.SoundAllowed(enabled, new(23, 0), false), "silent critical or ordinary reminders do not bypass quiet");
            Assert(!AlarmAudioPolicy.SoundAllowed(disabled, new(23, 0), true), "critical alone is insufficient");
            Assert(AlarmAudioPolicy.SoundAllowed(disabled, new(12, 0), false), "ordinary sounds work outside quiet hours");
            var allDay = Settings(("quiet_enabled", "1"), ("quiet_start", "00:00"), ("quiet_end", "00:00"), ("critical_override", "1"));
            Assert(AlarmAudioPolicy.SoundAllowed(allDay, new(12, 0), true) && !AlarmAudioPolicy.SoundAllowed(allDay, new(12, 0), false), "full-day quiet uses the same explicit override rule");
        });
        check("Window mute global disable and zero volume always outrank the critical override", () =>
        {
            var critical = Settings(("quiet_enabled", "1"), ("critical_override", "1"));
            var disabled = Settings(("sound_enabled", "0"), ("quiet_enabled", "1"), ("critical_override", "1"));
            var zero = Settings(("volume", "0"), ("quiet_enabled", "1"), ("critical_override", "1"));
            foreach (var time in new[] { new TimeOnly(12, 0), new TimeOnly(23, 0) })
            {
                Assert(!AlarmAudioPolicy.SoundAllowed(critical, time, true, muted: true), "window mute wins");
                Assert(!AlarmAudioPolicy.SoundAllowed(disabled, time, true), "global disabled wins");
                Assert(!AlarmAudioPolicy.SoundAllowed(zero, time, true), "volume zero wins");
            }
            Assert(!AlarmAudioPolicy.SoundAllowed((_, _) => throw new Exception("Muted policy must not query settings"), new(12, 0), true, muted: true), "explicit mute short-circuits settings reads");
        });
        check("Quiet-hours disabled leaves normal audio available even inside stored quiet boundaries", () =>
        {
            var disabled = Settings(("quiet_enabled", "0"), ("quiet_start", "00:00"), ("quiet_end", "00:00"));
            Assert(AlarmAudioPolicy.SoundAllowed(disabled, new(0, 0), false) && AlarmAudioPolicy.SoundAllowed(disabled, new(23, 59), false), "disabled quiet hours do not suppress audio");
            Assert(AlarmAudioPolicy.SoundAllowed(Settings(), new(23, 0), false), "fresh preferences permit audio");
        });
        check("Malformed quiet times use defined boundaries without becoming an all-day silent or audible rule", () =>
        {
            foreach (string malformed in new[] { "", "broken", "24:00", "9:00", "09:00:00", " 09:00 " })
            {
                var setting = Settings(("quiet_enabled", "1"), ("quiet_start", malformed), ("quiet_end", malformed));
                Assert(!AlarmAudioPolicy.SoundAllowed(setting, new(22, 0), false), "invalid times use the default quiet start");
                Assert(!AlarmAudioPolicy.SoundAllowed(setting, new(7, 59), false) && AlarmAudioPolicy.SoundAllowed(setting, new(8, 0), false), "invalid times use the default quiet end");
                Assert(AlarmAudioPolicy.SoundAllowed(setting, new(12, 0), false), "invalid times do not suppress the entire day");
            }
        });
    }

    private static Func<string, string, string> Settings(params (string Key, string Value)[] values)
    {
        var settings = values.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        return (key, fallback) => settings.GetValueOrDefault(key, fallback);
    }

    private static SqliteConnection Open(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        connection.Open(); return connection;
    }

    private static void Execute(string file, string sql)
    {
        using var connection = Open(file); using var command = connection.CreateCommand();
        command.CommandText = sql; command.ExecuteNonQuery();
    }

    private static string? RawValue(string file, string key)
    {
        using var connection = Open(file); using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key=$key;";
        command.Parameters.AddWithValue("$key", key); return command.ExecuteScalar() as string;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
