using Microsoft.Data.Sqlite;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Relios.Core;

public enum ImportItemKind { New, Identical, Conflict }

public sealed record ImportPreviewItem(int Index, Reminder Incoming, Reminder? Existing,
    ImportItemKind Kind, int MatchingDefinitions);

public sealed class ImportPreview
{
    public IReadOnlyList<ImportPreviewItem> Items { get; }
    public int NewCount => Items.Count(x => x.Kind == ImportItemKind.New);
    public int IdenticalCount => Items.Count(x => x.Kind == ImportItemKind.Identical);
    public int ConflictCount => Items.Count(x => x.Kind == ImportItemKind.Conflict);
    internal IReadOnlyList<Reminder> SourceRecords { get; }
    internal string SnapshotStamp { get; }

    internal ImportPreview(IReadOnlyList<Reminder> records, IEnumerable<ImportPreviewItem> items, string stamp)
    {
        SourceRecords = Array.AsReadOnly(records.ToArray());
        Items = Array.AsReadOnly(items.ToArray());
        SnapshotStamp = stamp;
    }
}

public sealed record ImportResult(int Added, int IdenticalSkipped, int ConflictsSkipped);

public sealed partial class Store
{
    public sealed record ExportFile(int Format, List<Reminder> Reminders);
    internal const int MaxJsonBytes = 128 * 1024 * 1024;
    internal const int MaxJsonRecords = 10000;
    private const string JsonLimitMessage = "JSON aktarım sınırı 128 MiB ve 10.000 hatırlatmadır. Daha büyük arşivler için tam veritabanı yedeğini kullan.";

    public string ExportJson()
    {
        using var stream = new MemoryStream();
        WriteJson(stream);
        return Encoding.UTF8.GetString(stream.GetBuffer(),0,checked((int)stream.Length));
    }

    public void WriteJson(Stream destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var connection = ReadOnlyConnection(file);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT "+Columns+" FROM reminders WHERE deleted=0 AND state<>2 ORDER BY id";
        using var rows = command.ExecuteReader();
        using var writer = new Utf8JsonWriter(destination,new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteNumber(nameof(ExportFile.Format),3);
        writer.WriteStartArray(nameof(ExportFile.Reminders));
        int count = 0;
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if (++count > MaxJsonRecords) throw new ArgumentException(JsonLimitMessage);
            JsonSerializer.Serialize(writer,ReadReminder(rows) with { LinkedNote = null });
            if (writer.BytesCommitted + writer.BytesPending > MaxJsonBytes) throw new ArgumentException(JsonLimitMessage);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        if (writer.BytesCommitted + writer.BytesPending > MaxJsonBytes) throw new ArgumentException(JsonLimitMessage);
        writer.Flush();
    }

    public async Task<ImportPreview> PreviewImportFileAsync(string path, CancellationToken token = default)
    {
        using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaxJsonBytes) throw new ArgumentException(JsonLimitMessage);
        using var reader = new StreamReader(stream,Encoding.UTF8,true);
        string json = await reader.ReadToEndAsync(token).ConfigureAwait(false);
        return await Task.Run(() => PreviewImport(json),token).ConfigureAwait(false);
    }

    public ImportPreview PreviewImport(string text)
    {
        var incoming = ParseImport(text);
        List<Reminder> existing;
        lock (gate) existing = ReadReminders("WHERE deleted=0");
        return new ImportPreview(incoming, ClassifyImport(incoming, existing), DefinitionStamp(existing));
    }

    // Preview decisions never replace existing records. Recheck definitions in the same
    // write transaction as insertion; a stale preview must be reviewed again.
    public ImportResult ApplyImport(ImportPreview preview, bool includeConflicts)
    {
        ArgumentNullException.ThrowIfNull(preview);
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            var existing = ReadReminders("WHERE deleted=0", tx);
            if (DefinitionStamp(existing) != preview.SnapshotStamp)
                throw new InvalidOperationException("Hatırlatmalar önizlemeden sonra değişti. Hiçbir kayıt aktarılmadı; dosyayı yeniden açıp önizlemeyi kontrol et.");
            var items = ClassifyImport(preview.SourceRecords, existing);
            int added = 0, identical = 0, conflicts = 0;
            foreach (var item in items)
            {
                if (item.Kind == ImportItemKind.Identical) { identical++; continue; }
                if (item.Kind == ImportItemKind.Conflict && !includeConflicts) { conflicts++; continue; }
                Write(item.Incoming, tx);
                added++;
            }
            tx.Commit();
            return new ImportResult(added, identical, conflicts);
        }
    }

    // Kept for callers that do not need an interactive preview. A differing definition
    // requires an explicit choice; it is never silently discarded by this convenience API.
    public int ImportJson(string text)
    {
        var preview = PreviewImport(text);
        if (preview.ConflictCount != 0)
            throw new InvalidOperationException("Aynı başlık ve takvimde farklı içerikli kayıtlar var. İçe aktarma önizlemesinden nasıl aktarılacaklarını seç.");
        return ApplyImport(preview, false).Added;
    }

    private static IReadOnlyList<Reminder> ParseImport(string text)
    {
        if (text is null || text.Length > MaxJsonBytes) throw new ArgumentException(JsonLimitMessage);
        ExportFile data;
        try { data = JsonSerializer.Deserialize<ExportFile>(text) ?? throw new ArgumentException("Geçersiz aktarım dosyası."); }
        catch (JsonException) { throw new ArgumentException("Aktarım dosyası okunamadı. Geçerli bir Relios JSON dosyası seç."); }
        if (data.Format is not (1 or 2 or 3) || data.Reminders is null) throw new ArgumentException("Desteklenmeyen aktarım biçimi.");
        if (data.Reminders.Count > MaxJsonRecords) throw new ArgumentException(JsonLimitMessage);
        var result = new List<Reminder>(data.Reminders.Count);
        foreach (var item in data.Reminders)
        {
            if (item is null || item.Title is null || item.Notes is null || item.Category is null || item.Priority is null || item.Exceptions is null)
                throw new ArgumentException("Eksik hatırlatma bilgisi.");
            var record = item with { Id = 0, LinkedNote = null, Deleted = false, State = ReminderState.Paused, Scheduled = true, SnoozeUntil = null };
            Schedule.Validate(record);
            // The database stores wall-clock values to whole seconds. Classify the exact
            // representation that will be saved, including imports from external JSON tools.
            record = record with { Anchor = ReadWall(Wall(record.Anchor)), Due = ReadWall(Wall(record.Due)), EndDate = record.EndDate?.Date };
            Schedule.Validate(record);
            result.Add(record);
        }
        return result.AsReadOnly();
    }

    private static (string, DateTime, RepeatKind, int, int, DateTime?, string) ImportKey(Reminder r) =>
        (TitleKey(r.Title), r.Anchor, r.Repeat, r.Interval, r.WeekMask, r.EndDate?.Date, r.Exceptions);

    // Titles match regardless of letter case. The invariant culture leaves the Turkish ı and İ
    // unchanged, so "Su faturası" and "SU FATURASI" would otherwise look like different records.
    // All four i letters therefore fold to one; the exact title still decides identical vs differing.
    internal static string TitleKey(string title)
    {
        var text = title.Trim();
        var key = new StringBuilder(text.Length);
        foreach (char c in text) key.Append(c is 'ı' or 'i' or 'İ' or 'I' ? 'I' : char.ToUpperInvariant(c));
        return key.ToString();
    }

    // Runtime progress is not definition content: a daily reminder whose next occurrence
    // advanced is still the same imported definition. Text differences are kept exact.
    private static Reminder Definition(Reminder r) => r with
    {
        Id = 0, LinkedNote = null, Due = r.Anchor, SnoozeUntil = null, Scheduled = true,
        State = ReminderState.Paused, Deleted = false, EndDate = r.EndDate?.Date
    };

    private sealed class DefinitionGroup
    {
        public required Reminder First { get; init; }
        public Dictionary<Reminder, Reminder> Definitions { get; } = new();
    }

    private static List<ImportPreviewItem> ClassifyImport(IReadOnlyList<Reminder> incoming, IEnumerable<Reminder> existing)
    {
        var groups = new Dictionary<(string, DateTime, RepeatKind, int, int, DateTime?, string), DefinitionGroup>();
        foreach (var record in existing)
        {
            var key = ImportKey(record);
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = new DefinitionGroup { First = record };
            group.Definitions.TryAdd(Definition(record), record);
        }
        var result = new List<ImportPreviewItem>(incoming.Count);
        for (int i = 0; i < incoming.Count; i++)
        {
            var record = incoming[i]; var key = ImportKey(record); var definition = Definition(record);
            bool exists = groups.TryGetValue(key, out var group);
            Reminder? exact = null;
            bool identical = exists && group!.Definitions.TryGetValue(definition, out exact);
            var kind = !exists ? ImportItemKind.New : identical ? ImportItemKind.Identical : ImportItemKind.Conflict;
            result.Add(new ImportPreviewItem(i + 1, record, exact ?? group?.First, kind, group?.Definitions.Count ?? 0));
            if (!exists) groups[key] = group = new DefinitionGroup { First = record };
            // Recognize repeats within the file as well as records already in the app.
            group!.Definitions.TryAdd(definition, record);
        }
        return result;
    }

    private static string DefinitionStamp(IEnumerable<Reminder> records)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var record in records)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(Definition(record) with { Id = record.Id });
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Export full plain-text notes from one read snapshot. No Store write lock
    /// is held while files are compressed, and an existing destination is never replaced.</summary>
    public int ExportNotesZip(string target, bool includeArchived = true, bool includeTrash = false, CancellationToken cancellationToken = default, IProgress<int>? progress = null)
    {
        target = Path.GetFullPath(target);
        if (File.Exists(target)) throw new IOException("Bu dosya zaten var. Farklı bir dosya adı seç.");
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, ".Relios-notes-" + Guid.NewGuid().ToString("N") + ".tmp");
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = DatabaseFileName(file), Vfs=FileVfs, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 3 }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT id,title,content,pinned,archived,deleted,created_at,updated_at FROM notes WHERE (deleted=0 AND (archived=0 OR $archive=1)) OR (deleted=1 AND $trash=1) ORDER BY id;";
                command.Parameters.AddWithValue("$archive", includeArchived ? 1 : 0);
                command.Parameters.AddWithValue("$trash", includeTrash ? 1 : 0);
                using var rows = command.ExecuteReader();
                int count = 0;
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Encoding.UTF8))
                    {
                        var entries = new List<NoteExportEntry>();
                        while (rows.Read())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            long id = rows.GetInt64(0); string title = rows.GetString(1), body = rows.GetString(2);
                            string folder = rows.GetBoolean(5) ? "Cop-kutusu" : rows.GetBoolean(4) ? "Arsiv" : "Notlar";
                            string name = folder + "/" + id.ToString("D10", CultureInfo.InvariantCulture) + "_" + SafeNoteName(title) + ".txt";
                            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                            {
                                writer.Write(title); writer.Write("\n\n");
                                for (int start = 0; start < body.Length; start += 4096)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    writer.Write(body.AsSpan(start, Math.Min(4096, body.Length - start)));
                                }
                            }
                            entries.Add(new NoteExportEntry(id, title, name, rows.GetBoolean(3), rows.GetBoolean(4), rows.GetBoolean(5), ReadUtc(rows.GetString(6)), ReadUtc(rows.GetString(7))));
                            count++;
                            if (count == 1 || count % 16 == 0) progress?.Report(count);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        progress?.Report(count);
                        cancellationToken.ThrowIfCancellationRequested();
                        using var index = zip.CreateEntry("Notlar-bilgisi.json", CompressionLevel.Optimal).Open();
                        JsonSerializer.Serialize(index, new NotesExportManifest(1, DateTimeOffset.UtcNow, includeArchived, includeTrash, entries), new JsonSerializerOptions { WriteIndented = true });
                    }
                    output.Flush(true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, target, false);
                return count;
            }
        }
        finally { try { File.Delete(temporary); } catch { } }
    }

    private static string SafeNoteName(string title)
    {
        // Fixed Windows rules also work when the same exporter is tested on another OS.
        const string invalid = "<>:\"/\\|?*";
        var name = new string(title.Take(60).Select(c => char.IsControl(c) || invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        // The numeric prefix prevents DOS device names (CON, NUL, COM1, ...) and dot paths.
        return string.IsNullOrEmpty(name) ? "Adsiz-not" : name;
    }

    private sealed record NoteExportEntry(long Id, string Title, string File, bool Pinned, bool Archived, bool Deleted, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
    private sealed record NotesExportManifest(int Format, DateTimeOffset ExportedAt, bool IncludesArchive, bool IncludesTrash, List<NoteExportEntry> Notes);
}
