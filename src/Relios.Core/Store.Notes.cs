using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;

namespace Relios.Core;

public sealed partial class Store
{
    // Called inside the main database migration transaction. Full database backups include notes.
    private void CreateNotesSchema(SqliteTransaction tx)
    {
        Exec("""
            CREATE TABLE notes(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              title TEXT NOT NULL, content TEXT NOT NULL, search_text TEXT NOT NULL,
              created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
              revision INTEGER NOT NULL DEFAULT 1 CHECK(revision>=1),
              pinned INTEGER NOT NULL DEFAULT 0, archived INTEGER NOT NULL DEFAULT 0,
              deleted INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX notes_view ON notes(deleted,archived,pinned,updated_at);
            """, tx);
    }

    private static readonly CultureInfo NoteCulture = CultureInfo.GetCultureInfo("tr-TR");
    private static string NoteSearchKey(string text) => text.Normalize(NormalizationForm.FormC).ToUpper(NoteCulture);

    private static void ValidateNote(Note note)
    {
        if (note.Title is null || string.IsNullOrWhiteSpace(note.Title) || note.Title.Length > Note.MaxTitleLength)
            throw new ArgumentException("Not başlığı 1–200 karakter olmalı.");
        if (note.Content is null || note.Content.Length > Note.MaxContentLength)
            throw new ArgumentException("Bir not en fazla 100.000 karakter içerebilir.");
        if (note.Id < 0 || note.Revision < 0 || (note.Id == 0 && note.Revision != 0) || (note.Id != 0 && note.Revision == 0))
            throw new ArgumentException("Not kimliği veya sürümü geçersiz.");
    }

    private Note? ReadNote(long id, SqliteTransaction? tx = null)
    {
        using var command = Command("SELECT id,title,content,pinned,archived,deleted,revision,created_at,updated_at FROM notes WHERE id=$id;", tx, ("$id", id));
        using var row = command.ExecuteReader();
        return row.Read() ? new Note
        {
            Id = row.GetInt64(0), Title = row.GetString(1), Content = row.GetString(2),
            Pinned = row.GetBoolean(3), Archived = row.GetBoolean(4), Deleted = row.GetBoolean(5),
            Revision = row.GetInt64(6), CreatedAt = ReadUtc(row.GetString(7)), UpdatedAt = ReadUtc(row.GetString(8))
        } : null;
    }

    public Note? GetNote(long id) { lock (gate) return ReadNote(id); }

    public Note SaveNote(Note note)
    {
        ArgumentNullException.ThrowIfNull(note);
        ValidateNote(note);
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            var previous = note.Id == 0 ? null : ReadNote(note.Id, tx);
            if (note.Id != 0 && (previous is null || previous.Revision != note.Revision))
                throw new InvalidOperationException("Bu not başka bir işlemde değişti. Metnin pencerede korunuyor; dışa aktarabilir veya son kaydı yeniden yükleyebilirsin.");
            if (previous is { Deleted: true } && note.Deleted && (note.Title != previous.Title || note.Content != previous.Content))
                throw new InvalidOperationException("Çöp kutusundaki notu düzenlemeden önce geri yükle.");
            if (previous is not null && note.Title == previous.Title && note.Content == previous.Content &&
                note.Pinned == previous.Pinned && note.Archived == previous.Archived && note.Deleted == previous.Deleted)
            {
                tx.Commit();
                return previous;
            }
            var now = DateTimeOffset.UtcNow;
            var fields = new (string, object?)[]
            {
                ("$title", note.Title), ("$content", note.Content),
                ("$search", NoteSearchKey(note.Title + "\n" + note.Content)),
                ("$updated", Utc(now)), ("$pinned", note.Pinned ? 1 : 0),
                ("$archived", note.Archived ? 1 : 0), ("$deleted", note.Deleted ? 1 : 0)
            };
            long id;
            if (previous is null)
            {
                Exec("INSERT INTO notes(title,content,search_text,created_at,updated_at,pinned,archived,deleted) VALUES($title,$content,$search,$updated,$updated,$pinned,$archived,$deleted);", tx, fields);
                id = Convert.ToInt64(Scalar("SELECT last_insert_rowid();", tx), CultureInfo.InvariantCulture);
            }
            else
            {
                if (previous.Revision == long.MaxValue) throw new InvalidOperationException("Not sürümü sınırına ulaşıldı.");
                var changed = Exec("UPDATE notes SET title=$title,content=$content,search_text=$search,updated_at=$updated,pinned=$pinned,archived=$archived,deleted=$deleted,revision=revision+1 WHERE id=$id AND revision=$revision;",
                    tx, [.. fields, ("$id", previous.Id), ("$revision", previous.Revision)]);
                if (changed != 1) throw new InvalidOperationException("Not değişti; kayıt işlemi uygulanmadı.");
                id = previous.Id;
            }
            var saved = ReadNote(id, tx)!;
            tx.Commit();
            return saved;
        }
    }

    public NoteSearchResult FindNotes(NoteView view, string query = "", int limit = 500)
    {
        if (!Enum.IsDefined(view)) throw new ArgumentOutOfRangeException(nameof(view));
        if (query is null || query.Length > 200) throw new ArgumentException("Arama en fazla 200 karakter olmalı.");
        if (limit < 1 || limit > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        string where = view switch
        {
            NoteView.Active => "deleted=0 AND archived=0",
            NoteView.Archived => "deleted=0 AND archived=1",
            NoteView.Trash => "deleted=1",
            _ => throw new ArgumentOutOfRangeException(nameof(view))
        };
        if (query.Trim().Length > 0) where += " AND instr(search_text,$query)>0";
        var args = new (string, object?)[] { ("$query", NoteSearchKey(query.Trim())), ("$limit", limit) };
        lock (gate)
        {
            int total = Convert.ToInt32(Scalar("SELECT COUNT(*) FROM notes WHERE " + where + ";", null, args), CultureInfo.InvariantCulture);
            using var command = Command("SELECT id,title,substr(content,1,140),pinned,archived,deleted,updated_at,revision FROM notes WHERE " + where + " ORDER BY pinned DESC,updated_at DESC,id DESC LIMIT $limit;", null, args);
            using var row = command.ExecuteReader();
            var items = new List<NoteSummary>();
            while (row.Read()) items.Add(new NoteSummary(row.GetInt64(0), row.GetString(1),
                row.GetString(2).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' '),
                row.GetBoolean(3), row.GetBoolean(4), row.GetBoolean(5), ReadUtc(row.GetString(6)), row.GetInt64(7)));
            return new NoteSearchResult(items, total);
        }
    }

    // The caller must explicitly put a note in the trash first. Stale requests never delete newer edits.
    public void DeleteNote(Note expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.Id <= 0 || !expected.Deleted) throw new InvalidOperationException("Yalnızca çöp kutusundaki not kalıcı olarak silinebilir.");
        lock (gate)
        {
            if (Exec("DELETE FROM notes WHERE id=$id AND revision=$revision AND deleted=1;", null,
                ("$id", expected.Id), ("$revision", expected.Revision)) != 1)
                throw new InvalidOperationException("Not değişti veya zaten silindi. Listeyi yenileyip tekrar dene.");
        }
    }
}
