using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("Relios.Tests")]

namespace Relios.Core;

public sealed record RestorePreview(string SourceName, DateTimeOffset SourceModifiedAt, int SourceSchemaVersion,
    int ReminderCount, int NoteCount, int ArchivedNoteCount, int TrashedNoteCount, int PendingAlarmCount,
    int ActiveReminderCount, int OverdueReminderCount);

/// <summary>A private, verified snapshot of exactly the data the user reviewed.</summary>
public sealed class PreparedRestore : IDisposable
{
    internal PreparedRestore(string activePath, string directory, string id, string hash, RestorePreview preview)
    { ActivePath = activePath; Directory = directory; Id = id; Hash = hash; Preview = preview; }
    internal string ActivePath { get; }
    internal string Directory { get; }
    internal string Id { get; }
    internal string Hash { get; }
    internal string SnapshotPath => Path.Combine(Directory, "incoming.db");
    internal bool RetainForRecovery { get; set; }
    internal bool Consumed { get; set; }
    internal bool Disposed { get; private set; }
    public RestorePreview Preview { get; }
    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        if (!RetainForRecovery) Recovery.DeletePreparedDirectory(Directory);
    }
}

public sealed record RestoreResult(string PreviousBackupPath, RestorePreview Preview);
public enum RestoreRecoveryOutcome { None, Restored, PreviousDataKept }
public sealed record RestoreRecoveryResult(RestoreRecoveryOutcome Outcome, string? PreviousBackupPath = null);
internal enum RestoreCheckpoint { PreviousBackupCreated, JournalWritten, DatabaseCopied }

/// <summary>
/// A restore uses SQLite's backup destination transaction, never file replacement of a live database.
/// The caller owns the application's single-instance lock and closes all Stores/workers before Apply.
/// Before opening a Store at startup, RecoverInterrupted resolves any retained operation marker.
/// </summary>
public static class Recovery
{
    private const string RestoreIdKey = "relios_restore_id";
    private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss";
    private static readonly JsonSerializerOptions JournalJson = new()
    { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private sealed record Journal(int Version, string Id);
    private sealed record Preparation(int Version, string Id, string DatabaseName);

    public static string ActiveDatabase(string folder)
    {
        string marker=Path.Combine(folder,"active-recovery.txt");
        if(!File.Exists(marker))return Path.Combine(folder,"reminders.db");
        string id=File.ReadAllText(marker).Trim();
        if(!Guid.TryParseExact(id,"N",out var generation))throw new IOException("Kurtarılan veri konumu okunamadı.");
        string path=Path.Combine(folder,"recovered-"+generation.ToString("N")+".db");
        if(!File.Exists(path))throw new IOException("Kurtarılan veri dosyası bulunamadı. Bir tam yedek seç.");
        return path;
    }

    public static string RescueTarget(string folder)=>Path.Combine(folder,"recovered-"+Guid.NewGuid().ToString("N")+".db");

    // Publish a verified database under a fresh name. The damaged database and its WAL
    // stay together, untouched. A crash before the atomic pointer switch keeps the old selection.
    public static void ActivateRescue(PreparedRestore prepared)
    {
        string target=prepared.ActivePath;
        if(prepared.Disposed||prepared.Consumed||!Regex.IsMatch(Path.GetFileName(target),@"^recovered-[0-9a-f]{32}\.db$") ||
           File.Exists(target)||Hash(prepared.SnapshotPath,CancellationToken.None)!=prepared.Hash)
            throw new IOException("Kurtarma kopyası doğrulanamadı.");
        using(var source=Open(prepared.SnapshotPath,true))ValidateDatabase(source,CancellationToken.None);
        string folder=Path.GetDirectoryName(target)!;
        string temp=Path.Combine(folder,".active-"+prepared.Id+".tmp");
        try
        {
            File.Move(prepared.SnapshotPath,target,false);
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { f.Write(System.Text.Encoding.ASCII.GetBytes(Path.GetFileNameWithoutExtension(target)[10..])); f.Flush(true); }
            File.Move(temp,Path.Combine(folder,"active-recovery.txt"),true);
            prepared.Consumed=true;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }

    public static PreparedRestore Prepare(string sourcePath, string activePath, DateTimeOffset now,
        TimeZoneInfo zone, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(zone);
        sourcePath = Path.GetFullPath(sourcePath);
        activePath = Path.GetFullPath(activePath);
        if (SamePath(sourcePath, activePath))
            throw new ArgumentException("Çalışan veritabanı geri yükleme kaynağı olamaz. Daha önce oluşturulmuş bir tam yedek seç.");
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Seçilen yedek bulunamadı.");
        if (File.Exists(JournalPath(activePath)))
            throw new InvalidOperationException("Önceki geri yükleme işlemi henüz sonuçlandırılmadı. Programı yeniden aç.");
        token.ThrowIfCancellationRequested();
        var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(sourcePath), TimeSpan.Zero);
        int sourceVersion;
        using (var source = Open(sourcePath, true))
            sourceVersion = ValidateDatabase(source, token).Version;

        string id = Guid.NewGuid().ToString("N");
        string directory = PreparedDirectory(activePath, id);
        Directory.CreateDirectory(directory);
        string incoming = Path.Combine(directory, "incoming.db");
        try
        {
            using (var ownership = new FileStream(Path.Combine(directory, "operation.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(ownership, new Preparation(1, id, Path.GetFileName(activePath)), JournalJson); ownership.Flush(true); }
            // The backup API captures a consistent snapshot, including any legitimate source WAL.
            // The external source is only ever opened read-only.
            Store.CopyDatabase(sourcePath, incoming, token);
            using (var staged = Open(incoming, true)) sourceVersion = ValidateDatabase(staged, token).Version;
            if (sourceVersion < 5)
            {
                token.ThrowIfCancellationRequested();
                // Migration touches only this private copy; migration backups stay in its directory.
                using var migrated = new Store(incoming);
            }
            RestorePreview preview;
            using (var staged = Open(incoming, false))
            {
                ConfigureWritable(staged);
                var data = ValidateDatabase(staged, token);
                var reminders = ReadReminders(staged, 5, token);
                var active = reminders.Where(r => !r.Deleted && r.State == ReminderState.Active).ToList();
                int overdue = CountOverdue(staged,active,now,zone,token);
                preview = new RestorePreview(Path.GetFileName(sourcePath), modified, sourceVersion,
                    data.Reminders, data.Notes, data.ArchivedNotes, data.TrashedNotes, data.Pending,
                    active.Count, overdue);
                token.ThrowIfCancellationRequested();
                using var tx = staged.BeginTransaction();
                Execute(staged, $"""
                    INSERT OR REPLACE INTO settings(key,value)
                    SELECT '{Store.RestorePausePrefix}' || id, category FROM reminders
                    WHERE state=0 AND deleted=0 AND repeat<>0 AND category IN (SELECT category FROM category_pauses);
                    """, tx);
                Execute(staged, "UPDATE reminders SET state=1 WHERE state=0;", tx);
                Execute(staged, "DELETE FROM settings WHERE key='backup_last_success_utc';", tx);
                using var command = staged.CreateCommand();
                command.Transaction = tx;
                command.CommandText = "INSERT INTO settings(key,value) VALUES($key,$id) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
                command.Parameters.AddWithValue("$key", RestoreIdKey);
                command.Parameters.AddWithValue("$id", id);
                command.ExecuteNonQuery();
                tx.Commit();
            }
            using (var staged = Open(incoming, true)) ValidateDatabase(staged, token);
            token.ThrowIfCancellationRequested();
            return new PreparedRestore(activePath, directory, id, Hash(incoming, token), preview);
        }
        catch { DeletePreparedDirectory(directory); throw; }
    }

    private static int CountOverdue(SqliteConnection staged, List<Reminder> active, DateTimeOffset now, TimeZoneInfo zone, CancellationToken token)
    {
        var queued = new HashSet<long>();
        using var command = staged.CreateCommand();
        command.CommandText = "SELECT reminder_id,available_at FROM pending";
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if (ReadUtc(rows.GetString(1)) <= now) queued.Add(rows.GetInt64(0));
        }
        return active.Count(r => queued.Contains(r.Id) ||
            (r.SnoozeUntil is {} snooze ? snooze <= now : r.Scheduled && Schedule.ToUtc(r.Due,zone) <= now));
    }

    public static RestoreResult Apply(PreparedRestore prepared, string activePath, CancellationToken token = default)
        => ApplyCore(prepared, activePath, token, null);

    internal static RestoreResult ApplyForTesting(PreparedRestore prepared, string activePath,
        Action<RestoreCheckpoint> checkpoint, CancellationToken token = default)
        => ApplyCore(prepared, activePath, token, checkpoint);

    private static RestoreResult ApplyCore(PreparedRestore prepared, string activePath,
        CancellationToken token, Action<RestoreCheckpoint>? checkpoint)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        activePath = Path.GetFullPath(activePath);
        if (prepared.Disposed || prepared.Consumed) throw new InvalidOperationException("Bu geri yükleme hazırlığı artık kullanılamaz. Yedeği yeniden seç.");
        if (!SamePath(activePath, prepared.ActivePath)) throw new InvalidOperationException("Geri yükleme farklı bir veri klasörü için hazırlanmış.");
        if (!File.Exists(activePath)) throw new InvalidOperationException("Mevcut veritabanı bulunamadı. Boş bir veritabanı oluşturulmadı.");
        if (File.Exists(JournalPath(activePath))) throw new InvalidOperationException("Önceki geri yükleme tamamlanmadan yeni işlem başlatılamaz.");
        token.ThrowIfCancellationRequested();
        if (!File.Exists(prepared.SnapshotPath) || !string.Equals(Hash(prepared.SnapshotPath, token), prepared.Hash, StringComparison.Ordinal))
            throw new InvalidOperationException("Hazırlanan yedek değişti veya bulunamadı. Yedeği yeniden seç.");

        string previous = PreviousBackupPath(activePath, prepared.Id);
        using (var source = Open(prepared.SnapshotPath, true))
        {
            ValidateDatabase(source, token);
            if (!string.Equals(ReadRestoreId(source), prepared.Id, StringComparison.Ordinal) || Count(source, "SELECT COUNT(*) FROM reminders WHERE state=0;") != 0)
                throw new InvalidOperationException("Hazırlanan geri yükleme durumu doğrulanamadı.");
            using var sourceRead = source.BeginTransaction(deferred: true);
            Scalar(source, "SELECT COUNT(*) FROM sqlite_schema;", sourceRead);
            using var current = Open(activePath, false);
            ConfigureWritable(current);
            // Retain an exclusive lock on this connection between transactions. Another database
            // client must not write after the before-restore snapshot and before the restore commit.
            Execute(current, "PRAGMA locking_mode=EXCLUSIVE; BEGIN EXCLUSIVE; COMMIT;");
            ValidateDatabase(current, token);
            SavePreviousSnapshot(current, previous, token);
            checkpoint?.Invoke(RestoreCheckpoint.PreviousBackupCreated);
            token.ThrowIfCancellationRequested();
            WriteJournal(activePath, new Journal(1, prepared.Id));
            prepared.RetainForRecovery = true;
            checkpoint?.Invoke(RestoreCheckpoint.JournalWritten);
            token.ThrowIfCancellationRequested();

            // CopySnapshot always calls sqlite3_backup_finish. Until SQLITE_DONE, cancellation or
            // failure rolls back its destination write transaction. SQLite also recovers that
            // transaction on the next open following process termination.
            Store.CopySnapshot(source, current, token);
            checkpoint?.Invoke(RestoreCheckpoint.DatabaseCopied);
            ValidateDatabase(current, CancellationToken.None);
            if (ReadRestoreId(current) != prepared.Id)
                throw new InvalidOperationException("Geri yükleme sonucu doğrulanamadı. Önceki verinin yedeği korundu.");
            prepared.Consumed = true;
        }
        // A cleanup failure does not turn a committed restore into a reported failed restore.
        // The durable marker lets the next startup finish this exact cleanup safely.
        if (TryDeleteJournal(activePath))
        {
            prepared.RetainForRecovery = false;
            DeletePreparedDirectory(prepared.Directory);
        }
        return new RestoreResult(previous, prepared.Preview);
    }

    /// <summary>Call under the app's single-instance lock, before creating any Store.</summary>
    public static RestoreRecoveryResult RecoverInterrupted(string activePath)
    {
        activePath = Path.GetFullPath(activePath);
        string marker = JournalPath(activePath);
        if (!File.Exists(marker))
        {
            CleanupAbandonedPreparations(activePath);
            return new(RestoreRecoveryOutcome.None);
        }
        if (new FileInfo(marker).Length > 4096) throw new InvalidOperationException("Geri yükleme işlem kaydı geçersiz. Mevcut veriler değiştirilmedi.");
        Journal journal;
        try { journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(marker), JournalJson) ?? throw new JsonException(); }
        catch (JsonException ex) { throw new InvalidOperationException("Geri yükleme işlem kaydı okunamadı. Mevcut veriler değiştirilmedi.", ex); }
        if (journal.Version != 1 || !Guid.TryParseExact(journal.Id, "N", out var id) || id.ToString("N") != journal.Id)
            throw new InvalidOperationException("Geri yükleme işlem kaydı desteklenmiyor. Mevcut veriler değiştirilmedi.");
        string previous = PreviousBackupPath(activePath, journal.Id);
        if (!File.Exists(activePath) || !File.Exists(previous))
            throw new InvalidOperationException("Geri yükleme dosyaları eksik. Otomatik olarak boş veritabanı oluşturulmadı.");
        bool restored;
        // ReadWrite (not Create) permits SQLite to roll back its own hot rollback journal, if any.
        // No incoming file is installed automatically here: either the transaction committed or
        // the previous database remains, and both outcomes are fully validated before normal use.
        using (var current = Open(activePath, false))
        {
            ValidateDatabase(current, CancellationToken.None);
            restored = ReadRestoreId(current) == journal.Id;
        }
        if (!TryDeleteJournal(activePath))
            throw new IOException("Geri yükleme tamamlandı ancak işlem kaydı kapatılamadı. Veriler korundu; programı yeniden aç.");
        DeletePreparedDirectory(PreparedDirectory(activePath, journal.Id));
        CleanupAbandonedPreparations(activePath);
        return new(restored ? RestoreRecoveryOutcome.Restored : RestoreRecoveryOutcome.PreviousDataKept, previous);
    }

    private static void SavePreviousSnapshot(SqliteConnection current, string target, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temporary = target + ".tmp";
        if (File.Exists(target) || File.Exists(temporary)) throw new IOException("Geri dönüş yedeği zaten var. İşlem yeniden hazırlanmalı.");
        try
        {
            using (var reserve = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            using (var destination = Open(temporary, false))
            {
                ConfigureWritable(destination);
                Store.CopySnapshot(current, destination, token);
                ValidateDatabase(destination, token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target, false);
        }
        finally { DeleteDatabaseFiles(temporary); }
    }

    private static void ConfigureWritable(SqliteConnection connection)
    {
        Execute(connection, "PRAGMA busy_timeout=3000; PRAGMA foreign_keys=ON; PRAGMA trusted_schema=OFF; PRAGMA synchronous=FULL;");
        string mode = Scalar(connection, "PRAGMA journal_mode=DELETE;")?.ToString() ?? "";
        if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Veritabanı başka bir işlem tarafından kullanılıyor. Geri yükleme başlatılamadı.");
    }

    private static SqliteConnection Open(string path, bool readOnly)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Store.DatabaseFileName(path), Vfs=Store.FileVfs, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 3 }.ToString());
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA busy_timeout=3000; PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON;");
            if (readOnly) Execute(connection, "PRAGMA query_only=ON;");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private sealed record Validated(int Version, int Reminders, int Notes, int ArchivedNotes, int TrashedNotes, int Pending);
    private static Validated ValidateDatabase(SqliteConnection connection, CancellationToken token)
    {
        using var interrupt = token.Register(() => SQLitePCL.raw.sqlite3_interrupt(connection.Handle!));
        try { return ValidateDatabaseCore(connection, token); }
        catch (SqliteException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }
    private static Validated ValidateDatabaseCore(SqliteConnection connection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (version > 5) throw new InvalidOperationException("Bu yedek daha yeni bir Relios sürümüne ait. Geri yüklemek için uyumlu sürümü kullan.");
        if (version < 1) throw new InvalidOperationException("Seçilen dosya desteklenen bir Relios tam yedeği değil.");
        ValidateSchema(connection, version);
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check;";
            using var rows = check.ExecuteReader();
            if (!rows.Read() || rows.GetString(0) != "ok" || rows.Read()) throw new InvalidOperationException("Yedek bütünlük kontrolünü geçemedi.");
        }
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA foreign_key_check;";
            using var rows = check.ExecuteReader();
            if (rows.Read()) throw new InvalidOperationException("Yedekte birbirine bağlı kayıtlar eksik veya tutarsız.");
        }
        token.ThrowIfCancellationRequested();
        var reminders = ReadReminders(connection, version, token);
        foreach (var reminder in reminders) Schedule.Validate(reminder);
        int pending = 0, notes = 0, archived = 0, trashed = 0;
        if (version >= 2)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id,reminder_id,scheduled_wall,available_at,snoozed" + (version >= 3 ? ",shown_at" : "") + " FROM pending;";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                if (rows.GetInt64(0) <= 0 || rows.GetInt64(1) <= 0) throw InvalidData();
                ReadWall(rows.GetString(2)); ReadUtc(rows.GetString(3)); ReadBoolean(rows, 4);
                if (version >= 3 && !rows.IsDBNull(5)) ReadUtc(rows.GetString(5));
                pending = checked(pending + 1);
            }
        }
        if (version >= 4)
        {
            using(var cmd=connection.CreateCommand())
            {
                cmd.CommandText="SELECT occurrence,days,available_at,dismissed,shown_at FROM lead_alerts";
                using var row=cmd.ExecuteReader();while(row.Read()){token.ThrowIfCancellationRequested();ReadWall(row.GetString(0));if(row.GetInt32(1) is <1 or >366)throw InvalidData();ReadUtc(row.GetString(2));ReadBoolean(row,3);if(!row.IsDBNull(4))ReadUtc(row.GetString(4));}
            }
            using(var cmd=connection.CreateCommand())
            {
                cmd.CommandText="SELECT category,start_day,resume_day FROM category_pauses";
                using var row=cmd.ExecuteReader();while(row.Read()){var start=ReadWall(row.GetString(1));var resume=ReadWall(row.GetString(2));if(string.IsNullOrWhiteSpace(row.GetString(0))||row.GetString(0).Length>80||start.TimeOfDay!=TimeSpan.Zero||resume.TimeOfDay!=TimeSpan.Zero||resume<=start)throw InvalidData();}
            }
            if(version>=5)
            {
                using var cmd=connection.CreateCommand();
                cmd.CommandText="SELECT started_at FROM category_pauses WHERE started_at IS NOT NULL";
                using var rows=cmd.ExecuteReader();
                while(rows.Read())ReadUtc(rows.GetString(0));
            }
            if(Count(connection,"SELECT COUNT(*) FROM pending WHERE moved NOT IN (0,1)")>0)throw InvalidData();
        }
        if (version >= 3)
        {
            if (Count(connection, "SELECT COUNT(*) FROM notes WHERE length(title)>200 OR length(content)>100000;") > 0) throw InvalidData();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id,title,content,created_at,updated_at,revision,pinned,archived,deleted FROM notes;";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string title = rows.GetString(1), content = rows.GetString(2);
                if (rows.GetInt64(0) <= 0 || string.IsNullOrWhiteSpace(title) || title.Length > Note.MaxTitleLength || content.Length > Note.MaxContentLength || rows.GetInt64(5) < 1) throw InvalidData();
                ReadUtc(rows.GetString(3)); ReadUtc(rows.GetString(4)); ReadBoolean(rows, 6);
                bool isArchived = ReadBoolean(rows, 7), isDeleted = ReadBoolean(rows, 8);
                notes = checked(notes + 1);
                if (isDeleted) trashed++;
                else if (isArchived) archived++;
            }
        }
        if (Count(connection, "SELECT COUNT(*) FROM settings WHERE length(key)>80 OR trim(key)='' OR length(value)>4000;") > 0) throw InvalidData();
        if (Count(connection, "SELECT COUNT(*) FROM history WHERE length(title)>200 OR length(action)>1000;") > 0) throw InvalidData();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT at FROM history;";
            using var rows = command.ExecuteReader();
            while (rows.Read()) { token.ThrowIfCancellationRequested(); ReadUtc(rows.GetString(0)); }
        }
        return new(version, reminders.Count, notes, archived, trashed, pending);
    }

    private static List<Reminder> ReadReminders(SqliteConnection connection, int version, CancellationToken token)
    {
        if (Count(connection, "SELECT COUNT(*) FROM reminders WHERE length(title)>200 OR length(notes)>12000 OR length(category)>80 OR length(priority)>20;") > 0) throw InvalidData();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id,title,notes,category,priority,anchor,due,snooze,repeat,interval,sound,state,deleted" +
            (version >= 2 ? ",scheduled,weekmask,end_date,pinned" : "") + (version >= 3 ? ",exceptions" : "") + (version >= 4 ? ",after_completion,day_only,day_alert,lead_days,linked_note" : "") + " FROM reminders;";
        using var rows = command.ExecuteReader();
        var result = new List<Reminder>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            long id = rows.GetInt64(0);
            if (id <= 0) throw InvalidData();
            var state = (ReminderState)rows.GetInt32(11);
            result.Add(new Reminder
            {
                Id = id, Title = rows.GetString(1), Notes = rows.GetString(2), Category = rows.GetString(3), Priority = rows.GetString(4),
                Anchor = ReadWall(rows.GetString(5)), Due = ReadWall(rows.GetString(6)), SnoozeUntil = rows.IsDBNull(7) ? null : ReadUtc(rows.GetString(7)),
                Repeat = (RepeatKind)rows.GetInt32(8), Interval = rows.GetInt32(9), Sound = ReadBoolean(rows, 10), State = state, Deleted = ReadBoolean(rows, 12),
                Scheduled = version >= 2 ? ReadBoolean(rows, 13) : state != ReminderState.Completed,
                WeekMask = version >= 2 ? rows.GetInt32(14) : 62, EndDate = version >= 2 && !rows.IsDBNull(15) ? ReadWall(rows.GetString(15)) : null,
                Pinned = version >= 2 && ReadBoolean(rows, 16), Exceptions = version >= 3 ? rows.GetString(17) : "",
                AfterCompletion = version >= 4 && ReadBoolean(rows,18), DayOnly = version >= 4 && ReadBoolean(rows,19), DayAlert = version >= 4 && ReadBoolean(rows,20), LeadDays = version >= 4 ? rows.GetString(21) : "", LinkedNote = version >= 4 && !rows.IsDBNull(22) ? rows.GetInt64(22) : null
            });
        }
        return result;
    }

    private static void ValidateSchema(SqliteConnection connection, int version)
    {
        // Only the app's own known DDL is accepted. Merely checking column names would allow
        // unexpected triggers, views or CHECK/default expressions to execute during restoration.
        var expected = ExpectedSchema(version);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type,name,sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*';";
        using var rows = command.ExecuteReader();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Read())
        {
            string name = rows.GetString(1);
            if (!expected.TryGetValue(name, out var sql) || rows.IsDBNull(2) || NormalizeSql(rows.GetString(2)) != NormalizeSql(sql) || !seen.Add(name))
                throw new InvalidOperationException("Yedeğin veri yapısı bu Relios sürümüyle eşleşmiyor. Mevcut veriler değiştirilmedi.");
        }
        if (seen.Count != expected.Count) throw new InvalidOperationException("Yedekte gerekli Relios tabloları veya dizinleri eksik.");
    }

    private static Dictionary<string, string> ExpectedSchema(int version)
    {
        string reminders = "CREATE TABLE reminders(id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT NOT NULL,notes TEXT NOT NULL,category TEXT NOT NULL,priority TEXT NOT NULL,anchor TEXT NOT NULL,due TEXT NOT NULL,snooze TEXT,repeat INTEGER NOT NULL,interval INTEGER NOT NULL CHECK(interval BETWEEN 1 AND 365),sound INTEGER NOT NULL,state INTEGER NOT NULL,deleted INTEGER NOT NULL DEFAULT 0";
        if (version >= 2) reminders += ",scheduled INTEGER NOT NULL DEFAULT 1,weekmask INTEGER NOT NULL DEFAULT 62,end_date TEXT,pinned INTEGER NOT NULL DEFAULT 0";
        if (version >= 3) reminders += ",exceptions TEXT NOT NULL DEFAULT ''";
        if (version >= 4) reminders += ",after_completion INTEGER NOT NULL DEFAULT 0,day_only INTEGER NOT NULL DEFAULT 0,day_alert INTEGER NOT NULL DEFAULT 0,lead_days TEXT NOT NULL DEFAULT '',linked_note INTEGER REFERENCES notes(id) ON DELETE SET NULL";
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["reminders"] = reminders + ")",
            ["history"] = "CREATE TABLE history(id INTEGER PRIMARY KEY,title TEXT NOT NULL,action TEXT NOT NULL,at TEXT NOT NULL)",
            ["settings"] = "CREATE TABLE settings(key TEXT PRIMARY KEY,value TEXT NOT NULL)"
        };
        if (version >= 2)
        {
            result["pending"] = "CREATE TABLE pending(id INTEGER PRIMARY KEY AUTOINCREMENT,reminder_id INTEGER NOT NULL REFERENCES reminders(id) ON DELETE CASCADE,scheduled_wall TEXT NOT NULL,available_at TEXT NOT NULL,snoozed INTEGER NOT NULL DEFAULT 0" + (version >= 3 ? ",shown_at TEXT" : "") + (version >= 4 ? ",moved INTEGER NOT NULL DEFAULT 0" : "") + ",UNIQUE(reminder_id,scheduled_wall))";
            result["pending_available"] = "CREATE INDEX pending_available ON pending(available_at)";
            result["reminder_due"] = "CREATE INDEX reminder_due ON reminders(state,deleted,scheduled,due)";
        }
        if (version >= 3)
        {
            result["notes"] = "CREATE TABLE notes(id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT NOT NULL,content TEXT NOT NULL,search_text TEXT NOT NULL,created_at TEXT NOT NULL,updated_at TEXT NOT NULL,revision INTEGER NOT NULL DEFAULT 1 CHECK(revision>=1),pinned INTEGER NOT NULL DEFAULT 0,archived INTEGER NOT NULL DEFAULT 0,deleted INTEGER NOT NULL DEFAULT 0)";
            result["notes_view"] = "CREATE INDEX notes_view ON notes(deleted,archived,pinned,updated_at)";
        }
        if (version >= 4)
        {
            result["lead_alerts"] = "CREATE TABLE lead_alerts(id INTEGER PRIMARY KEY AUTOINCREMENT,reminder_id INTEGER NOT NULL REFERENCES reminders(id) ON DELETE CASCADE,occurrence TEXT NOT NULL,days INTEGER NOT NULL,available_at TEXT NOT NULL,dismissed INTEGER NOT NULL DEFAULT 0,shown_at TEXT,UNIQUE(reminder_id,occurrence,days))";
            result["category_pauses"] = "CREATE TABLE category_pauses(category TEXT PRIMARY KEY,start_day TEXT NOT NULL,resume_day TEXT NOT NULL"+(version>=5?",started_at TEXT":"")+")";
        }
        return result;
    }

    private static string NormalizeSql(string sql)
    {
        var result = new System.Text.StringBuilder(sql.Length);
        bool quoted = false;
        for (int i = 0; i < sql.Length; i++)
        {
            char value = sql[i];
            if (value == '\'')
            {
                result.Append(value);
                if (quoted && i + 1 < sql.Length && sql[i + 1] == '\'') { result.Append(sql[++i]); continue; }
                quoted = !quoted;
            }
            else if (quoted) result.Append(value);
            else if (!char.IsWhiteSpace(value)) result.Append(char.ToUpperInvariant(value));
        }
        return result.ToString().TrimEnd(';');
    }
    private static bool ReadBoolean(SqliteDataReader row, int index) => row.GetInt64(index) switch { 0 => false, 1 => true, _ => throw InvalidData() };
    private static DateTime ReadWall(string value)
    {
        if (!DateTime.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw InvalidData();
        return date;
    }
    private static DateTimeOffset ReadUtc(string value)
    {
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) throw InvalidData();
        return date.ToUniversalTime();
    }
    private static InvalidOperationException InvalidData() => new("Yedekte geçersiz veya desteklenmeyen kayıt bilgisi var. Mevcut veriler değiştirilmedi.");
    private static object? Scalar(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    { using var command = connection.CreateCommand(); command.CommandText = sql; command.Transaction = transaction; return command.ExecuteScalar(); }
    private static int Count(SqliteConnection connection, string sql) => checked(Convert.ToInt32(Scalar(connection, sql), CultureInfo.InvariantCulture));
    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    { using var command = connection.CreateCommand(); command.CommandText = sql; command.Transaction = transaction; command.ExecuteNonQuery(); }
    private static string? ReadRestoreId(SqliteConnection connection)
    { using var command = connection.CreateCommand(); command.CommandText = "SELECT value FROM settings WHERE key=$key;"; command.Parameters.AddWithValue("$key", RestoreIdKey); return command.ExecuteScalar() as string; }
    private static string Hash(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        int length;
        while ((length = stream.Read(buffer)) != 0) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, length); }
        token.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string JournalPath(string active) => active + ".restore-pending.json";
    private static string PreparedDirectory(string active, string id) => Path.Combine(Path.GetDirectoryName(active)!, "Recovery", "restore-" + id);
    private static string PreviousBackupPath(string active, string id) => Path.Combine(Path.GetDirectoryName(active)!, "Backups", "Before-restore-" + id + ".db");
    private static void WriteJournal(string active, Journal journal)
    {
        string path = JournalPath(active), temporary = path + "." + journal.Id + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, journal, JournalJson); stream.Flush(true); }
            File.Move(temporary, path, false);
        }
        finally { try { File.Delete(temporary); } catch { } }
    }
    private static bool TryDeleteJournal(string active)
    { try { File.Delete(JournalPath(active)); return true; } catch { return false; } }
    private static void DeleteDatabaseFiles(string file)
    { foreach (var path in new[] { file, file + "-wal", file + "-shm", file + "-journal" }) try { File.Delete(path); } catch { } }
    private static void CleanupAbandonedPreparations(string active)
    {
        string folder = Path.Combine(Path.GetDirectoryName(active)!, "Recovery");
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var directory in Directory.EnumerateDirectories(folder, "restore-*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                    string name = Path.GetFileName(directory);
                    if (!Regex.IsMatch(name, "^restore-[0-9a-f]{32}$")) continue;
                    string ownership = Path.Combine(directory, "operation.json");
                    if (!File.Exists(ownership) || new FileInfo(ownership).Length > 4096) continue;
                    var operation = JsonSerializer.Deserialize<Preparation>(File.ReadAllText(ownership), JournalJson);
                    if (operation?.Version != 1 || operation.Id != name[8..] || operation.DatabaseName != Path.GetFileName(active)) continue;
                    DeletePreparedDirectory(directory);
                }
                catch { /* Unexpected files remain untouched; abandoned preparation never blocks startup. */ }
            }
        }
        catch { }
    }
    private static void DeletePrivateCopyTemporaries(string folder)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, ".Relios-backup-*", SearchOption.TopDirectoryOnly))
                if (Regex.IsMatch(Path.GetFileName(file), @"^\.Relios-backup-[0-9a-f]{32}\.tmp(?:-(?:wal|shm|journal))?$"))
                    try { File.Delete(file); } catch { }
        }
        catch { }
    }
    internal static void DeletePreparedDirectory(string directory)
    {
        // This path is created internally with an unguessable ID. Do not recursively delete
        // arbitrary files if an unexpected file was later placed in the preparation directory.
        DeleteDatabaseFiles(Path.Combine(directory, "incoming.db"));
        DeletePrivateCopyTemporaries(directory);
        try { File.Delete(Path.Combine(directory, "operation.json")); } catch { }
        string backups = Path.Combine(directory, "Backups");
        try
        {
            if (Directory.Exists(backups))
            {
                foreach (var path in Directory.EnumerateFiles(backups, "Before-v?-*.db"))
                    if (Regex.IsMatch(Path.GetFileName(path), @"^Before-v[23]-[0-9a-f]{32}\.db$")) DeleteDatabaseFiles(path);
                DeletePrivateCopyTemporaries(backups);
                Directory.Delete(backups, false);
            }
        }
        catch { }
        try { Directory.Delete(directory, false); } catch { }
    }
}
