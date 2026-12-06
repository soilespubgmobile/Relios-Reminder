using Relios.Core;

internal static class NoteTests
{
    internal static void Run(Action<string, Action> check, string temp)
    {
        string Fresh() => Path.Combine(temp, "notes-" + Guid.NewGuid().ToString("N") + ".db");
        void WithStore(Action<Store, string> test)
        {
            string path = Fresh();
            using var store = new Store(path);
            test(store, path);
        }
        check("Notes preserve Unicode and exact multiline content after reopen", () => WithStore((store, path) =>
        {
            const string body = "  İlk satır ığüşöç İI\r\nİkinci satır 🕒\n\tson  ";
            var note = store.SaveNote(new Note { Title = "Günlük plan", Content = body });
            Assert(note.Id > 0 && note.Revision == 1, "new identity/revision");
            using var reopened = new Store(path);
            Assert(reopened.GetNote(note.Id) == note, "reopened exact record");
            Assert(reopened.GetNote(note.Id)!.Content == body, "content preserved");
        }));
        check("Note save is optimistic and prevents stale content overwrite", () => WithStore((store, path) =>
        {
            var initial = store.SaveNote(new Note { Title = "Özgün", Content = "ilk" });
            using var other = new Store(path);
            var stale = other.GetNote(initial.Id)!;
            var saved = store.SaveNote(initial with { Content = "güncel" });
            Assert(saved.Revision == initial.Revision + 1, "revision increments");
            Reject<InvalidOperationException>(() => other.SaveNote(stale with { Content = "eski editör" }));
            Assert(store.GetNote(initial.Id)!.Content == "güncel", "latest save remains");
            Assert(store.SaveNote(saved) == saved, "unchanged saves do not change revision/time");
        }));
        check("Note archive, trash and restore preserve text and original archive state", () => WithStore((store, _) =>
        {
            var note = store.SaveNote(new Note { Title = "Arşiv", Content = "kalıcı metin", Pinned = true });
            note = store.SaveNote(note with { Archived = true });
            Assert(store.FindNotes(NoteView.Active).Total == 0, "archived hidden from active");
            Assert(store.FindNotes(NoteView.Archived).Items.Single().Id == note.Id, "archived visible");
            note = store.SaveNote(note with { Deleted = true });
            Assert(store.FindNotes(NoteView.Archived).Total == 0, "trash hidden from archive");
            Assert(store.FindNotes(NoteView.Trash).Items.Single().Id == note.Id, "trash visible");
            Reject<InvalidOperationException>(() => store.SaveNote(note with { Content = "çöpte değişiklik" }));
            note = store.SaveNote(note with { Deleted = false });
            Assert(note.Archived && note.Pinned && note.Content == "kalıcı metin", "state restored without lost text");
            Assert(store.FindNotes(NoteView.Trash).Total == 0, "restored removed from trash");
        }));
        check("Permanent note deletion requires trash and matching revision", () => WithStore((store, _) =>
        {
            var note = store.SaveNote(new Note { Content = "sakla" });
            Reject<InvalidOperationException>(() => store.DeleteNote(note));
            var trashed = store.SaveNote(note with { Deleted = true });
            var restored = store.SaveNote(trashed with { Deleted = false });
            Reject<InvalidOperationException>(() => store.DeleteNote(trashed));
            Assert(store.GetNote(note.Id) == restored, "stale delete cannot destroy restored note");
            var final = store.SaveNote(restored with { Deleted = true });
            store.DeleteNote(final);
            Assert(store.GetNote(final.Id) is null && store.FindNotes(NoteView.Trash).Total == 0, "deleted only requested note");
        }));
        check("Turkish note search is literal, normalized and searches title and content", () => WithStore((store, _) =>
        {
            var a = store.SaveNote(new Note { Title = "İş planı", Content = "IĞDIR 100% _tam_ \"alıntı\" cafe\u0301" });
            var b = store.SaveNote(new Note { Title = "İstanbul", Content = "başka" });
            Assert(store.FindNotes(NoteView.Active, "iş").Items.Single().Id == a.Id, "Turkish dotted i");
            Assert(store.FindNotes(NoteView.Active, "ığdır").Items.Single().Id == a.Id, "Turkish dotless i");
            Assert(store.FindNotes(NoteView.Active, "%").Total == 1, "percent treated literally");
            Assert(store.FindNotes(NoteView.Active, "_").Total == 1, "underscore treated literally");
            Assert(store.FindNotes(NoteView.Active, "café").Items.Single().Id == a.Id, "Unicode canonical normalization");
            Assert(store.FindNotes(NoteView.Active, "' OR 1=1 --").Total == 0, "query is data");
            Assert(store.FindNotes(NoteView.Active, "İSTANBUL").Items.Single().Id == b.Id, "title search");
        }));
        check("Notes list prioritizes pinned items and bounds returned content", () => WithStore((store, _) =>
        {
            var pinned = store.SaveNote(new Note { Title = "Sabit", Content = new string('a', 1000), Pinned = true });
            for (int i = 0; i < 5; i++) store.SaveNote(new Note { Title = "Not " + i });
            var result = store.FindNotes(NoteView.Active, limit: 3);
            Assert(result.Total == 6 && result.Items.Count == 3, "bounded list with total");
            Assert(result.Items[0].Id == pinned.Id && result.Items[0].Preview.Length == 140, "pin and snippet");
            Reject<ArgumentOutOfRangeException>(() => store.FindNotes((NoteView)99));
            Reject<ArgumentOutOfRangeException>(() => store.FindNotes(NoteView.Active, limit: 0));
        }));
        check("Invalid note edits fail without changing prior data", () => WithStore((store, _) =>
        {
            var note = store.SaveNote(new Note { Title = "Geçerli", Content = "korunacak" });
            Reject<ArgumentException>(() => store.SaveNote(note with { Title = " " }));
            Reject<ArgumentException>(() => store.SaveNote(note with { Content = new string('x', Note.MaxContentLength + 1) }));
            Reject<ArgumentException>(() => store.SaveNote(note with { Title = new string('x', Note.MaxTitleLength + 1) }));
            Reject<ArgumentException>(() => store.SaveNote(note with { Content = null! }));
            Reject<ArgumentException>(() => store.SaveNote(new Note { Id = note.Id, Revision = 0 }));
            Assert(store.GetNote(note.Id) == note, "invalid edits rolled back");
            Assert(store.FindNotes(NoteView.Active).Total == 1, "no invalid new rows");
        }));
        check("Full database backup includes active, archived and trashed notes", () => WithStore((store, _) =>
        {
            var active = store.SaveNote(new Note { Title = "Etkin", Content = "a" });
            var archived = store.SaveNote(new Note { Title = "Arşiv", Archived = true, Content = "b" });
            var trash = store.SaveNote(new Note { Title = "Çöp", Deleted = true, Content = "c" });
            string backupPath = Fresh();
            store.Backup(backupPath);
            using var backup = new Store(backupPath);
            Assert(backup.GetNote(active.Id) == active && backup.GetNote(archived.Id) == archived && backup.GetNote(trash.Id) == trash, "full note backup");
            Assert(backup.CheckIntegrity() == "ok", "backup integrity");
        }));
    }

    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
