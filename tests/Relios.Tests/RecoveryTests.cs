using Microsoft.Data.Sqlite;
using Relios.Core;
using System.Security.Cryptography;

internal static class RecoveryTests
{
    private static readonly DateTime When = new(2026, 12, 7, 9, 0, 0);
    private static readonly DateTimeOffset Now = new(When, TimeSpan.Zero);
    internal static void Run(Action<string, Action> check, string temp)
    {
        string Folder()
        {
            string path = Path.Combine(temp, "recovery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path); return path;
        }

        check("Restore preview preserves source/current and describes a frozen complete snapshot", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            string original = Digest(active), incoming = Digest(source);
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            Assert(prepared.Preview.ReminderCount == 2 && prepared.Preview.NoteCount == 3, "complete counts");
            Assert(prepared.Preview.PendingAlarmCount == 1 && prepared.Preview.OverdueReminderCount == 2, "late schedule and queued alarm both counted");
            Assert(prepared.Preview.ArchivedNoteCount == 1 && prepared.Preview.TrashedNoteCount == 1, "archive/trash summary");
            Assert(Digest(active) == original && Digest(source) == incoming, "preview changes neither original file");
            using (var changedSource = new Store(source))
            {
                var first = changedSource.Load().First();
                changedSource.Save(first with { Title = "Changed after preview" });
            }
            var result = Recovery.Apply(prepared, active);
            using var restored = new Store(active);
            Assert(restored.Load().First().Title == "Chosen", "applies the reviewed snapshot, not a subsequently changed source");
            Assert(restored.Load().All(r => r.State == ReminderState.Paused), "all active reminders paused");
            Assert(restored.Ready(Now.AddDays(1)).Count == 0, "no surprise alarm");
            Assert(restored.Snapshot().Pending.Count == 1, "pending retained");
            Assert(restored.GetNote(1)!.Content == "  Chosen\r\nİğdır 🕒\nson  ", "exact note text");
            Assert(restored.FindNotes(NoteView.Archived).Total == 1 && restored.FindNotes(NoteView.Trash).Total == 1, "note states retained");
            Assert(restored.Setting("theme", "") == "Midnight", "settings restored");
            Assert(restored.LastSuccessfulBackupUtc is null, "old successful backup time not presented as new");
            using var previous = new Store(result.PreviousBackupPath);
            Assert(previous.Load().First().Title == "Current" && previous.Ready(Now).Count == 1, "complete previous state preserved");
            Assert(!File.Exists(active + ".restore-pending.json"), "successful restore marker cleaned");
        });

        check("Restore preview counts expired snoozes and scheduled alarms once per active reminder", () =>
        {
            var folder = Folder();
            string source = Path.Combine(folder, "alerts.db"), active = Path.Combine(folder, "active.db");
            using (var s = new Store(source))
            {
                var previous = When.AddDays(-2);
                Reminder R(string name) => new() { Title = name, Anchor = previous, Due = previous };
                var expired = s.Save(R("Expired"));
                var later = s.Save(R("Future snooze"));
                var both = s.Save(R("Two due occurrences") with { Repeat = RepeatKind.Daily });
                var paused = s.Save(R("Paused"));
                var deleted = s.Save(R("Deleted"));
                var past = Now.AddDays(-2);
                s.GenerateDue(past, TimeZoneInfo.Utc);
                foreach (var alarm in s.Ready(past))
                    s.Act(alarm.Id, AlarmAction.Snooze, past, alarm.ReminderId == later ? Now.AddDays(1) : Now);
                s.ChangeState(paused, ReminderState.Paused);
                s.ChangeState(deleted, ReminderState.Active, deleted: true);
                Assert(s.Get(expired)!.Scheduled == false && s.Get(both)!.Scheduled, "fixture has queued and scheduled due times");
            }
            using var p = Recovery.Prepare(source,active,Now,TimeZoneInfo.Utc);
            Assert(p.Preview.PendingAlarmCount == 5 && p.Preview.OverdueReminderCount == 2, "future, inactive and duplicate occurrences excluded");
        });

        check("A restored category skips its break while reminders await manual activation across restarts", () =>
        {
            var folder = Folder();
            string source = Path.Combine(folder, "break.db"), active = Path.Combine(folder, "active.db");
            var first = When.AddDays(1);
            var end = When.AddDays(4).Date;
            long weekly, manual, relative, once;
            using (var s = new Store(source))
            {
                var r = new Reminder { Title = "Weekly", Anchor = first, Due = first, Repeat = RepeatKind.Weekly };
                weekly = s.Save(r);
                manual = s.Save(r with { Title = "Already paused", State = ReminderState.Paused });
                relative = s.Save(r with { Title = "Relative", Anchor = When, Due = When, AfterCompletion = true });
                once = s.Save(r with { Title = "Once", Repeat = RepeatKind.Once });
                s.GenerateDue(Now,TimeZoneInfo.Utc);
                s.Act(s.Ready(Now).Single().Id,AlarmAction.Snooze,Now,Now.AddDays(2));
                s.PauseCategory(r.Category,end,Now.AddHours(1),TimeZoneInfo.Utc);
            }
            using (new Store(active)) { }
            using (var p = Recovery.Prepare(source,active,Now.AddDays(2),TimeZoneInfo.Utc)) Recovery.Apply(p,active);
            var resume = new DateTimeOffset(end.AddHours(10),TimeSpan.Zero);
            using (var s = new Store(active))
            {
                s.GenerateDue(resume,TimeZoneInfo.Utc);
                Assert(s.Ready(resume).Count == 0 && s.Get(relative)!.State == ReminderState.Paused, "cleanup cannot activate restored relative alarms");
                Assert(s.Get(manual)!.Due == first && s.Get(manual)!.State == ReminderState.Paused, "already individually paused reminder retained");
            }
            using var reopened = new Store(active);
            foreach (var id in new[]{weekly,relative,once}) reopened.ChangeState(id,ReminderState.Active);
            reopened.GenerateDue(resume,TimeZoneInfo.Utc);
            Assert(reopened.Ready(resume).Single().ReminderId == once, "only the missed one-off returns");
            Assert(reopened.Get(weekly)!.Due == first.AddDays(7) && reopened.Get(relative)!.Due == end.AddDays(7).Add(When.TimeOfDay), "both recurring schedules continue in phase");
        });

        check("Manually pausing a reactivated restored reminder preserves the user's pending recurrence", () =>
        {
            var folder=Folder();
            string source=Path.Combine(folder,"source.db"), target=Path.Combine(folder,"active.db");
            var first=When.AddDays(1);
            var resume=Now.AddDays(4);
            using(var s=new Store(source))
            {
                s.Save(new Reminder{Title="Weekly",Anchor=first,Due=first,Repeat=RepeatKind.Weekly});
                s.PauseCategory("Kişisel",resume.Date,Now,TimeZoneInfo.Utc);
            }
            using(new Store(target)){}
            using(var prepared=Recovery.Prepare(source,target,Now,TimeZoneInfo.Utc)) Recovery.Apply(prepared,target);
            using(var s=new Store(target))
            {
                s.ChangeState(1,ReminderState.Active);
                s.ChangeState(1,ReminderState.Paused);
            }
            using var reopened=new Store(target);
            reopened.GenerateDue(resume,TimeZoneInfo.Utc);
            Assert(reopened.Get(1)!.Due==first && reopened.Get(1)!.State==ReminderState.Paused,"manual pause kept");
            reopened.ChangeState(1,ReminderState.Active);
            reopened.GenerateDue(resume,TimeZoneInfo.Utc);
            Assert(reopened.Ready(resume).Single().ScheduledWall==first,"missed occurrence preserved");
        });

        check("Restore preview excludes skipped category repeats and counts preserved overdue alarms", () =>
        {
            var folder=Folder();
            string source=Path.Combine(folder,"source.db"), target=Path.Combine(folder,"active.db");
            using(var s=new Store(source))
            {
                var weekly=new Reminder{Title="Held",Anchor=When,Due=When,Repeat=RepeatKind.Weekly};
                s.Save(weekly);
                s.GenerateDue(Now,TimeZoneInfo.Utc); // Already pending before the break.
                var next=When.AddDays(1);
                s.Save(weekly with{Title="Skipped",Anchor=next,Due=next});
                s.Save(weekly with{Title="One-off",Anchor=next,Due=next,Repeat=RepeatKind.Once});
                s.PauseCategory(weekly.Category,When.AddDays(4).Date,Now.AddHours(1),TimeZoneInfo.Utc);
            }
            using(new Store(target)){}
            using var prepared=Recovery.Prepare(source,target,Now.AddDays(2),TimeZoneInfo.Utc);
            Assert(prepared.Preview.OverdueReminderCount==2 && prepared.Preview.ActiveReminderCount==3,"only preserved reminders counted");
            Recovery.Apply(prepared,target);
            using var restored=new Store(target);
            foreach(var r in restored.Load())restored.ChangeState(r.Id,ReminderState.Active);
            Assert(restored.CategoryPauses().Count==1,"preview projection did not consume the break");
            restored.GenerateDue(Now.AddDays(4),TimeZoneInfo.Utc);
            Assert(restored.Ready(Now.AddDays(4)).Count==2,"preview matches delivery");
        });

        check("Restored pending alarms stay inactive until explicit reminder resume", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            Recovery.Apply(prepared, active);
            using var restored = new Store(active);
            restored.GenerateDue(Now.AddHours(1), TimeZoneInfo.Utc);
            Assert(restored.Ready(Now.AddHours(1)).Count == 0, "generation does not arm paused data");
            restored.ChangeState(1, ReminderState.Active);
            Assert(restored.Ready(Now.AddHours(1)).Single().ReminderId == 1, "explicit resume reveals preserved pending alarm");
        });

        check("Restore rejects the active database, unknown schema and unexpected trigger without mutation", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db");
            Create(active, "Current"); string before = Digest(active);
            Reject<ArgumentException>(() => Recovery.Prepare(active, active, Now, TimeZoneInfo.Utc));
            string future = Path.Combine(folder, "future.db");
            using (var c = Connection(future)) { c.Open(); Execute(c, "PRAGMA user_version=99;"); }
            string futureBefore = Digest(future);
            Reject<InvalidOperationException>(() => Recovery.Prepare(future, active, Now, TimeZoneInfo.Utc));
            Assert(Digest(future) == futureBefore, "future source bytes preserved");
            string trigger = Path.Combine(folder, "trigger.db"); Create(trigger, "Trigger");
            using (var c = Connection(trigger)) { c.Open(); Execute(c, "CREATE TRIGGER unexpected BEFORE UPDATE ON reminders BEGIN SELECT RAISE(IGNORE); END;"); }
            string triggerBefore = Digest(trigger);
            Reject<InvalidOperationException>(() => Recovery.Prepare(trigger, active, Now, TimeZoneInfo.Utc));
            Assert(Digest(trigger) == triggerBefore && Digest(active) == before, "rejected source/current remain unchanged");
        });

        check("Restore rejects broken foreign keys and invalid domain values", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen"); string before = Digest(active);
            using (var c = Connection(source)) { c.Open(); Execute(c, "PRAGMA foreign_keys=OFF; UPDATE pending SET reminder_id=999999;"); }
            Reject<InvalidOperationException>(() => Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc));
            using (var c = Connection(source)) { c.Open(); Execute(c, "UPDATE pending SET reminder_id=1; UPDATE reminders SET sound=7;"); }
            Reject<InvalidOperationException>(() => Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc));
            Assert(Digest(active) == before, "bad incoming records never reach current database");
        });

        check("Restore detects a modified prepared copy before touching the current database", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen"); string before = Digest(active);
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            using (var c = Connection(prepared.SnapshotPath)) { c.Open(); Execute(c, "UPDATE reminders SET title='Tampered';"); }
            Reject<InvalidOperationException>(() => Recovery.Apply(prepared, active));
            Assert(Digest(active) == before && !File.Exists(active + ".restore-pending.json"), "tampered preparation rejected before mutation");
        });

        check("Restore accepts expanded Unicode search keys and rejects oversized UTF16 note text", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            using (var store = new Store(source)) store.SaveNote(new Note { Title = "Unicode", Content = new string('\u0344', 60_000) });
            using (var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc))
                Assert(prepared.Preview.NoteCount == 4, "derived normalized search text may exceed raw content length");
            using (var c = Connection(source))
            {
                c.Open(); using var command = c.CreateCommand();
                command.CommandText = "UPDATE notes SET title=$title WHERE id=1;";
                command.Parameters.AddWithValue("$title", string.Concat(Enumerable.Repeat("🕒", 150)));
                command.ExecuteNonQuery();
            }
            Reject<InvalidOperationException>(() => Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc));
        });

        foreach (int version in new[] { 1, 2 })
        {
            int schema = version;
            check($"Restore safely migrates schema {schema} in a private copy and preserves original backup", () =>
            {
                string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "legacy.db");
                Create(active, "Current"); CreateLegacy(source, schema); string before = Digest(source);
                using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
                Assert(prepared.Preview.SourceSchemaVersion == schema && prepared.Preview.NoteCount == 0, "legacy preview");
                Assert(Digest(source) == before, "migration never edits source");
                Recovery.Apply(prepared, active);
                using var restored = new Store(active);
                Assert(restored.Get(1)!.Notes == "Legacy notes" && restored.Get(1)!.State == ReminderState.Paused, "legacy data preserved and paused");
                Assert(restored.Setting("theme", "") == "Midnight", "legacy settings");
                if (schema == 1) Assert(restored.Get(1)!.SnoozeUntil is not null, "legacy snooze remains");
                else Assert(restored.Snapshot().Pending.Single().Id == 42, "legacy pending identity remains");
            });
        }

        check("Interruption after previous backup but before restore journal leaves current data intact", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            Reject<SimulatedInterruption>(() => Recovery.ApplyForTesting(prepared, active, stage =>
            { if (stage == RestoreCheckpoint.PreviousBackupCreated) throw new SimulatedInterruption(); }));
            Assert(Recovery.RecoverInterrupted(active).Outcome == RestoreRecoveryOutcome.None, "no committed operation marker");
            using var unchanged = new Store(active);
            Assert(unchanged.Load().First().Title == "Current" && unchanged.Ready(Now).Count == 1, "prior state retained");
            Assert(Directory.GetFiles(Path.Combine(folder, "Backups"), "Before-restore-*.db").Length == 1, "recovery snapshot retained");
        });

        check("Interrupted restore before copy resumes the previous complete database", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            Reject<SimulatedInterruption>(() => Recovery.ApplyForTesting(prepared, active, stage =>
            { if (stage == RestoreCheckpoint.JournalWritten) throw new SimulatedInterruption(); }));
            Assert(File.Exists(active + ".restore-pending.json"), "interrupted marker retained");
            var result = Recovery.RecoverInterrupted(active);
            Assert(result.Outcome == RestoreRecoveryOutcome.PreviousDataKept && File.Exists(result.PreviousBackupPath), "old state correctly identified");
            using var unchanged = new Store(active);
            Assert(unchanged.Load().First().Title == "Current" && unchanged.Ready(Now).Count == 1, "old alarm and text remain");
            Assert(!File.Exists(active + ".restore-pending.json") && !Directory.Exists(prepared.Directory), "only operation's temporary files cleaned");
        });

        check("Interrupted restore after SQLite commit recovers the restored paused database", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            Reject<SimulatedInterruption>(() => Recovery.ApplyForTesting(prepared, active, stage =>
            { if (stage == RestoreCheckpoint.DatabaseCopied) throw new SimulatedInterruption(); }));
            var result = Recovery.RecoverInterrupted(active);
            Assert(result.Outcome == RestoreRecoveryOutcome.Restored, "committed marker recognized");
            using var restored = new Store(active);
            Assert(restored.Load().First().Title == "Chosen" && restored.Ready(Now.AddDays(1)).Count == 0, "committed data safely paused");
            using var previous = new Store(result.PreviousBackupPath!);
            Assert(previous.Load().First().Title == "Current", "rollback snapshot available");
        });

        check("Cancellation before restore copy retains current data and resolves its marker", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            using var cancellation = new CancellationTokenSource();
            Reject<OperationCanceledException>(() => Recovery.ApplyForTesting(prepared, active, stage =>
            { if (stage == RestoreCheckpoint.JournalWritten) cancellation.Cancel(); }, cancellation.Token));
            Assert(Recovery.RecoverInterrupted(active).Outcome == RestoreRecoveryOutcome.PreviousDataKept, "cancelled operation leaves previous database");
            using var current = new Store(active); Assert(current.Load().First().Title == "Current", "prior text preserved");
        });

        check("Restore recovery rejects malformed paths and does not create a missing database", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen"); string before = Digest(active);
            string outside = Path.Combine(folder, "keep.txt"); File.WriteAllText(outside, "untouched");
            File.WriteAllText(active + ".restore-pending.json", "{\"Version\":1,\"Id\":\"../../keep.txt\"}");
            Reject<InvalidOperationException>(() => Recovery.RecoverInterrupted(active));
            Assert(File.ReadAllText(outside) == "untouched" && Digest(active) == before, "untrusted journal cannot target arbitrary files");
            File.Delete(active + ".restore-pending.json");
            using var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            Reject<SimulatedInterruption>(() => Recovery.ApplyForTesting(prepared, active, stage =>
            { if (stage == RestoreCheckpoint.JournalWritten) throw new SimulatedInterruption(); }));
            File.Delete(active);
            Reject<InvalidOperationException>(() => Recovery.RecoverInterrupted(active));
            Assert(!File.Exists(active), "missing current database is not silently recreated");
            Assert(Directory.GetFiles(Path.Combine(folder, "Backups"), "Before-restore-*.db").Length == 1, "previous full snapshot remains");
        });

        check("Abandoned preparation cleans only its own files", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            string unrelated = Path.Combine(prepared.Directory, "user-added.txt"); File.WriteAllText(unrelated, "keep");
            prepared.Dispose();
            Assert(File.Exists(unrelated) && !File.Exists(prepared.SnapshotPath), "no recursive deletion of unexpected files");
            Reject<InvalidOperationException>(() => Recovery.Apply(prepared, active));
        });

        check("Startup removes abandoned owned preparations and preserves unrelated directories", () =>
        {
            string folder = Folder(), active = Path.Combine(folder, "reminders.db"), source = Path.Combine(folder, "chosen.db");
            Create(active, "Current"); Create(source, "Chosen");
            var prepared = Recovery.Prepare(source, active, Now, TimeZoneInfo.Utc);
            string unrelated = Path.Combine(folder, "Recovery", "restore-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(unrelated); File.WriteAllText(Path.Combine(unrelated, "incoming.db"), "user file without ownership metadata");
            Assert(Recovery.RecoverInterrupted(active).Outcome == RestoreRecoveryOutcome.None, "normal startup state");
            Assert(!Directory.Exists(prepared.Directory), "owned abandoned snapshot removed");
            Assert(File.Exists(Path.Combine(unrelated, "incoming.db")), "unowned directory preserved");
            prepared.Dispose();
        });
    }

    private static void Create(string path, string title)
    {
        using var store = new Store(path);
        store.Save(new Reminder { Title = title, Anchor = When, Due = When, Repeat = RepeatKind.Daily });
        store.GenerateDue(Now, TimeZoneInfo.Utc);
        store.Save(new Reminder { Title = title + " late", Anchor = When.AddHours(-1), Due = When.AddHours(-1) });
        store.SaveNote(new Note { Title = title + " note", Content = "  " + title + "\r\nİğdır 🕒\nson  " });
        store.SaveNote(new Note { Title = title + " archive", Content = "archive", Archived = true });
        store.SaveNote(new Note { Title = title + " trash", Content = "trash", Deleted = true });
        store.SetSetting("theme", "Midnight");
        store.SetSetting("backup_last_success_utc", "2026-12-01T00:00:00.0000000Z");
    }
    private static void CreateLegacy(string path, int version)
    {
        using var c = Connection(path); c.Open();
        Execute(c, """
            CREATE TABLE reminders(id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT NOT NULL,notes TEXT NOT NULL,category TEXT NOT NULL,priority TEXT NOT NULL,anchor TEXT NOT NULL,due TEXT NOT NULL,snooze TEXT,repeat INTEGER NOT NULL,interval INTEGER NOT NULL CHECK(interval BETWEEN 1 AND 365),sound INTEGER NOT NULL,state INTEGER NOT NULL,deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE history(id INTEGER PRIMARY KEY,title TEXT NOT NULL,action TEXT NOT NULL,at TEXT NOT NULL);
            CREATE TABLE settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
            INSERT INTO reminders VALUES(1,'Legacy','Legacy notes','Kişisel','Normal','2026-12-07T09:00:00','2026-12-07T09:00:00','2026-12-07T09:15:00.0000000Z',3,1,1,0,0);
            INSERT INTO history VALUES(1,'Legacy','Created','2026-12-06T09:00:00.0000000Z');
            INSERT INTO settings VALUES('theme','Midnight');
            PRAGMA user_version=1;
            """);
        if (version == 2) Execute(c, """
            ALTER TABLE reminders ADD COLUMN scheduled INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE reminders ADD COLUMN weekmask INTEGER NOT NULL DEFAULT 62;
            ALTER TABLE reminders ADD COLUMN end_date TEXT;
            ALTER TABLE reminders ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE pending(id INTEGER PRIMARY KEY AUTOINCREMENT,reminder_id INTEGER NOT NULL REFERENCES reminders(id) ON DELETE CASCADE,scheduled_wall TEXT NOT NULL,available_at TEXT NOT NULL,snoozed INTEGER NOT NULL DEFAULT 0,UNIQUE(reminder_id,scheduled_wall));
            CREATE INDEX pending_available ON pending(available_at);
            CREATE INDEX reminder_due ON reminders(state,deleted,scheduled,due);
            UPDATE reminders SET snooze=NULL,due='2026-12-08T09:00:00';
            INSERT INTO pending VALUES(42,1,'2026-12-07T09:00:00','2026-12-07T09:15:00.0000000Z',1);
            PRAGMA user_version=2;
            """);
    }
    private static SqliteConnection Connection(string path) => new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
    private static void Execute(SqliteConnection connection, string sql) { using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private sealed class SimulatedInterruption : Exception { }
}
