using Relios.Core;
using System.IO.Compression;
using System.Text.Json;

internal static class TransferTests
{
    internal static void Run(Action<string, Action> check, string temp)
    {
        var time = new DateTime(2027, 3, 8, 9, 30, 0);
        Reminder R(string title = "Hatırlatma") => new() { Title = title, Notes = "Açıklama", Anchor = time, Due = time, Repeat = RepeatKind.Daily };
        string Json(params Reminder[] records) => JsonSerializer.Serialize(new Store.ExportFile(2, records.ToList()));
        void WithStore(Action<Store, string> test)
        {
            string folder = Path.Combine(temp, "transfer-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            using var store = new Store(Path.Combine(folder, "data.db")); test(store, folder);
        }

        check("Exported Turkish JSON over 32 MiB imports with all definitions intact", () => WithStore((store, folder) =>
        {
            string notes = new('ş',12000);
            for (int i=0; i<480; i++) store.Save(R("İş "+i) with { Notes=notes });
            string path = Path.Combine(folder,"aktarim.json");
            using (var output=File.Create(path)) store.WriteJson(output);
            Assert(new FileInfo(path).Length > 32L*1024*1024,"fixture exceeds the former file-picker limit");
            using var target = new Store(Path.Combine(folder,"target.db"));
            var preview = target.PreviewImportFileAsync(path).GetAwaiter().GetResult();
            Assert(target.ApplyImport(preview,false).Added==480,"all definitions imported");
            var rows=target.Load();
            Assert(rows.Count==480 && rows.All(r=>r.Notes==notes && r.State==ReminderState.Paused) &&
                rows.Select(r=>r.Title).SequenceEqual(store.Load().Select(r=>r.Title)), "exact Turkish text, titles and order preserved");
        }));
        check("JSON file import rejects an oversized file before reading it", () => WithStore((store, folder) =>
        {
            var file=Path.Combine(folder,"over-limit.json");
            using(var output=File.Create(file)) output.SetLength(Store.MaxJsonBytes+1L);
            Reject<ArgumentException>(()=>store.PreviewImportFileAsync(file).GetAwaiter().GetResult());
            Assert(store.Load().Count==0,"no partial import");
        }));
        check("JSON export enforces the same record and byte limits as file import", () => WithStore((store, _) =>
        {
            long template = store.Save(R("Sınır testi"));
            using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                { DataSource=store.DatabasePath, Pooling=false }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                WITH RECURSIVE ids(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM ids WHERE n < $copies)
                INSERT INTO reminders(title,notes,category,priority,anchor,due,repeat,interval,sound,state)
                SELECT r.title,r.notes,r.category,r.priority,r.anchor,r.due,r.repeat,r.interval,r.sound,r.state
                FROM reminders r CROSS JOIN ids WHERE r.id=$id
                """;
            cmd.Parameters.AddWithValue("$copies",Store.MaxJsonRecords);
            cmd.Parameters.AddWithValue("$id",template);
            cmd.ExecuteNonQuery();
            Reject<ArgumentException>(()=>store.WriteJson(Stream.Null));
            cmd.CommandText = "DELETE FROM reminders WHERE id>2000; UPDATE reminders SET notes=$notes";
            cmd.Parameters.AddWithValue("$notes",new string('ş',12000));
            cmd.ExecuteNonQuery();
            Reject<ArgumentException>(()=>store.WriteJson(Stream.Null));
        }));
        check("Import preview distinguishes new, exact and differing-content records without writes", () => WithStore((store, _) =>
        {
            var original = R(); long id = store.Save(original);
            var preview = store.PreviewImport(Json(R("Yeni"), original, original with { Notes = "Farklı açıklama" }));
            Assert(preview.NewCount == 1 && preview.IdenticalCount == 1 && preview.ConflictCount == 1, "three explicit groups");
            Assert(preview.Items[2].Existing?.Id == id && preview.Items[2].Incoming.Notes == "Farklı açıklama", "both comparison contents available");
            Assert(store.Load().Count == 1 && store.Get(id)!.Notes == original.Notes, "preview does not mutate");
        }));
        check("Import default preserves existing content and reports conflicts it skips", () => WithStore((store, _) =>
        {
            long id = store.Save(R());
            var preview = store.PreviewImport(Json(R(), R() with { Notes = "Başka metin" }, R("Yeni")));
            var result = store.ApplyImport(preview, false);
            Assert(result == new ImportResult(1, 1, 1), "all outcomes counted");
            Assert(store.Get(id)!.Notes == "Açıklama" && store.Load().Single(x => x.Title == "Yeni").State == ReminderState.Paused, "original preserved and new paused");
            Assert(store.Snapshot().Pending.Count == 0, "import does not create pending alarms");
        }));
        check("Explicit conflict import retains both definitions and is idempotent on repeat", () => WithStore((store, _) =>
        {
            long id = store.Save(R());
            var changed = R() with { Notes = "Yeni içerik", Category = "İş", Priority = "Yüksek", Sound = false, Pinned = true };
            string text = Json(R(), changed, changed);
            var preview = store.PreviewImport(text);
            Assert(preview.ConflictCount == 1 && preview.IdenticalCount == 2, "in-file repetition recognized");
            var first = store.ApplyImport(preview, true);
            Assert(first == new ImportResult(1, 2, 0), "one differing definition added");
            var added = store.Load().Single(x => x.Id != id);
            Assert(added.Notes == changed.Notes && added.Category == changed.Category && added.Priority == changed.Priority && !added.Sound && added.Pinned && added.State == ReminderState.Paused, "meaningful fields preserved");
            var second = store.ApplyImport(store.PreviewImport(text), true);
            Assert(second == new ImportResult(0, 3, 0) && store.Load().Count == 2, "repeated file creates no duplicates");
        }));
        check("Every meaningful non-schedule field is classified as an import conflict", () => WithStore((store, _) =>
        {
            var original = R(); store.Save(original);
            var variants = new[] { original with { Title = original.Title.ToUpperInvariant() }, original with { Notes = " " }, original with { Category = "İş" }, original with { Priority = "Kritik" }, original with { Sound = false }, original with { Pinned = true } };
            Assert(store.PreviewImport(Json(variants)).ConflictCount == variants.Length, "title text, notes, category, priority, sound and pin considered");
            Reject<InvalidOperationException>(() => store.ImportJson(Json(variants)));
            Assert(store.Load().Count == 1, "legacy wrapper does not silently drop content or partially insert");
        }));
        check("Turkish dotted and dotless i title case variants are import conflicts, not new records", () => WithStore((store, _) =>
        {
            var water = R("Su faturası"); var rent = R("Kira");
            store.Save(water); store.Save(rent);
            var preview = store.PreviewImport(Json(water with { Title = "SU FATURASI" }, rent with { Title = "KİRA" }, rent with { Title = "KIRA" }));
            Assert(preview.NewCount == 0 && preview.IdenticalCount == 0 && preview.ConflictCount == 3, "ı/I and i/İ variants match the existing title and calendar");
            Assert(store.ApplyImport(preview, false) == new ImportResult(0, 0, 3) && store.Load().Count == 2, "default import adds no duplicate");
            Assert(Store.TitleKey(" Işık ") == Store.TitleKey("IŞIK") && Store.TitleKey("İŞ") == Store.TitleKey("iş"), "title key folds case and the four i letters");
        }));
        check("Import preview tolerates alarm advancement but rejects edited definitions atomically", () => WithStore((store, folder) =>
        {
            long id = store.Save(R());
            var preview = store.PreviewImport(Json(R("Yeni")));
            store.GenerateDue(Schedule.ToUtc(time, TimeZoneInfo.Utc), TimeZoneInfo.Utc);
            Assert(store.ApplyImport(preview, false).Added == 1, "normal schedule progress does not invalidate definition preview");
            var stale = store.PreviewImport(Json(R("Başka"), R() with { Notes = "Gelen" }));
            using var other = new Store(Path.Combine(folder, "data.db"));
            var old = other.Get(id)!; other.Save(old with { Notes = "Dışarıda değişti" }, expected: old);
            Reject<InvalidOperationException>(() => store.ApplyImport(stale, true));
            Assert(store.Get(id)!.Notes == "Dışarıda değişti" && store.Load().All(x => x.Title != "Başka"), "stale preview writes nothing");
        }));
        check("Invalid import validates the whole input before any insertion and hides malformed payload", () => WithStore((store, _) =>
        {
            store.Save(R());
            Reject<ArgumentException>(() => store.PreviewImport(Json(R("Geçerli"), R(" "))));
            Reject<ArgumentException>(() => store.PreviewImport(JsonSerializer.Serialize(new Store.ExportFile(2, new List<Reminder> { null! }))));
            try { store.PreviewImport("{\"private-note-secret\": "); throw new Exception("expected malformed JSON rejection"); }
            catch (ArgumentException ex) { Assert(!ex.ToString().Contains("private-note-secret", StringComparison.Ordinal), "payload not attached to exception"); }
            Assert(store.Load().Count == 1, "no partial writes");
        }));
        check("Import detects duplicates within an empty destination and normalizes saved second precision", () => WithStore((store, _) =>
        {
            var precise = R() with { Anchor = time.AddTicks(1234), Due = time.AddTicks(1234) };
            var preview = store.PreviewImport(Json(precise, precise, precise with { Notes = "İkinci içerik" }));
            Assert(preview.NewCount == 1 && preview.IdenticalCount == 1 && preview.ConflictCount == 1, "file-local collisions explicit");
            Assert(store.ApplyImport(preview, true).Added == 2, "both distinct definitions imported");
            Assert(store.ImportJson(Json(precise)) == 0 && store.Load().All(r => r.Anchor == time), "saved and preview precision agree");
        }));
        check("Bulk notes export preserves exact Unicode text and safe unique Windows file names", () => WithStore((store, folder) =>
        {
            const string body = "  İlk satır İı ğüşöç\r\n\tİkinci 🕒\nson  ";
            var a = store.SaveNote(new Note { Title = "CON", Content = body });
            var b = store.SaveNote(new Note { Title = "CON", Content = body + "b" });
            var c = store.SaveNote(new Note { Title = "../a\\b:<c>?*\"|. ", Content = new string('ş', Note.MaxContentLength), Pinned = true });
            string output = Path.Combine(folder, "all.zip");
            Assert(store.ExportNotesZip(output) == 3, "all active notes exported");
            using var zip = ZipFile.OpenRead(output);
            var entries = zip.Entries.Where(e => e.FullName.EndsWith(".txt", StringComparison.Ordinal)).ToList();
            Assert(entries.Count == 3 && entries.Select(e => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3, "unique names");
            Assert(entries.All(e => e.FullName.StartsWith("Notlar/", StringComparison.Ordinal) && !e.Name.Contains('/') && !e.Name.Contains('\\') && !e.Name.Any(ch => "<>:\"|?*".Contains(ch))), "safe flat names");
            foreach (var note in new[] { a, b, c })
            {
                var entry = entries.Single(e => e.Name.StartsWith(note.Id.ToString("D10") + "_", StringComparison.Ordinal));
                using var reader = new StreamReader(entry.Open());
                Assert(reader.ReadToEnd() == note.Title + "\n\n" + note.Content, "complete original title/body");
            }
            using var index = JsonDocument.Parse(zip.GetEntry("Notlar-bilgisi.json")!.Open());
            Assert(index.RootElement.GetProperty("Notes").GetArrayLength() == 3, "metadata index includes all notes");
        }));
        check("Bulk note export has explicit archive and trash scopes", () => WithStore((store, folder) =>
        {
            store.SaveNote(new Note { Title = "Etkin" });
            store.SaveNote(new Note { Title = "Arşiv", Archived = true });
            store.SaveNote(new Note { Title = "Çöp", Deleted = true });
            store.SaveNote(new Note { Title = "Arşivden çöp", Archived = true, Deleted = true });
            Assert(store.ExportNotesZip(Path.Combine(folder, "default.zip")) == 2, "default includes archive, excludes trash");
            Assert(store.ExportNotesZip(Path.Combine(folder, "active.zip"), false, false) == 1, "active only");
            Assert(store.ExportNotesZip(Path.Combine(folder, "trash.zip"), false, true) == 3, "trash explicitly included regardless previous archive");
            Assert(store.ExportNotesZip(Path.Combine(folder, "everything.zip"), true, true) == 4, "all requested scopes");
        }));
        check("Bulk export includes notes beyond the UI list limit", () => WithStore((store, folder) =>
        {
            for (int i = 0; i < 501; i++) store.SaveNote(new Note { Title = "Not " + i, Content = "Tam metin " + i });
            Assert(store.FindNotes(NoteView.Active).Items.Count == 500, "fixture exceeds UI limit");
            string output = Path.Combine(folder, "many.zip");
            Assert(store.ExportNotesZip(output) == 501, "export is not limited to listed summaries");
            using var zip = ZipFile.OpenRead(output);
            Assert(zip.Entries.Count(x => x.Name.EndsWith(".txt", StringComparison.Ordinal)) == 501, "all text entries present");
        }));
        check("Bulk export never overwrites an existing destination", () => WithStore((store, folder) =>
        {
            store.SaveNote(new Note { Title = "Not", Content = "koru" });
            string output = Path.Combine(folder, "existing.zip"); File.WriteAllText(output, "original bytes");
            Reject<IOException>(() => store.ExportNotesZip(output));
            Assert(File.ReadAllText(output) == "original bytes" && !Directory.EnumerateFiles(folder, ".Relios-notes-*.tmp").Any(), "existing destination and clean temporary state");
        }));
        check("Cancellation after a note was written removes incomplete export and leaves notes unchanged", () => WithStore((store, folder) =>
        {
            var saved = store.SaveNote(new Note { Title = "Not", Content = new string('x', 10000) });
            store.SaveNote(new Note { Title = "Diğer", Content = "ikinci" });
            using var cancel = new CancellationTokenSource();
            string output = Path.Combine(folder, "cancelled.zip");
            Reject<OperationCanceledException>(() => store.ExportNotesZip(output, cancellationToken: cancel.Token, progress: new ImmediateProgress(_ => cancel.Cancel())));
            Assert(!File.Exists(output) && !Directory.EnumerateFiles(folder, ".Relios-notes-*.tmp").Any(), "partial package never published");
            Assert(store.GetNote(saved.Id) == saved && store.FindNotes(NoteView.Active).Total == 2, "source untouched");
        }));
        check("Note export uses a consistent read snapshot while another connection edits notes", () => WithStore((store, folder) =>
        {
            store.SaveNote(new Note { Title = "İlk", Content = "ilk" });
            var second = store.SaveNote(new Note { Title = "İkinci", Content = "eski metin" });
            using var other = new Store(Path.Combine(folder, "data.db"));
            bool edited = false;
            string output = Path.Combine(folder, "snapshot.zip");
            store.ExportNotesZip(output, progress: new ImmediateProgress(_ =>
            {
                if (edited) return; edited = true; other.SaveNote(second with { Content = "yeni metin" });
            }));
            using var zip = ZipFile.OpenRead(output);
            using var reader = new StreamReader(zip.Entries.Single(e => e.Name.StartsWith(second.Id.ToString("D10") + "_", StringComparison.Ordinal)).Open());
            Assert(edited && reader.ReadToEnd() == second.Title + "\n\neski metin" && store.GetNote(second.Id)!.Content == "yeni metin", "snapshot stable and writer was not held behind shared store lock");
        }));
    }

    private sealed class ImmediateProgress(Action<int> action) : IProgress<int>
    {
        public void Report(int value) => action(value);
    }
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
