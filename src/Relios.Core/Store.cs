using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text.Json;

namespace Relios.Core;

// Every call is serialized; alarm generation, schedule advancement and acknowledgement are transactional.
public sealed partial class Store : IDisposable
{
    // Nested recovery and backup paths may exceed the legacy 260-character Windows limit.
    internal static string? FileVfs => OperatingSystem.IsWindows()?"win32-longpath":null;
    internal static string DatabaseFileName(string path)
    {
        string absolute=Path.GetFullPath(path);
        if (!OperatingSystem.IsWindows() || absolute.StartsWith(@"\\?\",StringComparison.Ordinal))return absolute;
        return absolute.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+absolute[2..]:@"\\?\"+absolute;
    }
    private readonly SqliteConnection db;
    private readonly string file;
    private readonly object gate=new();
    private const string Columns="id,title,notes,category,priority,anchor,due,snooze,repeat,interval,sound,state,deleted,scheduled,weekmask,end_date,pinned,exceptions,after_completion,day_only,day_alert,lead_days,linked_note";
    private const string DateFormat="yyyy-MM-dd'T'HH:mm:ss";
    private static string Wall(DateTime d)=>d.ToString(DateFormat,CultureInfo.InvariantCulture);
    private static DateTime ReadWall(string s)=>DateTime.ParseExact(s,DateFormat,CultureInfo.InvariantCulture,DateTimeStyles.None);
    private static string Utc(DateTimeOffset d)=>d.UtcDateTime.ToString("O",CultureInfo.InvariantCulture);
    private static DateTimeOffset ReadUtc(string s)=>DateTimeOffset.Parse(s,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal).ToUniversalTime();
    private const string PendingSql="SELECT p.id,p.reminder_id,r.title,r.notes,r.category,r.priority,p.scheduled_wall,p.available_at,r.sound,p.snoozed,p.moved,r.day_only AND NOT r.day_alert,r.linked_note FROM pending p JOIN reminders r ON r.id=p.reminder_id";
    public Store(string file)
    {
        this.file=Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(this.file)!);
        db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=DatabaseFileName(this.file),Vfs=FileVfs,Pooling=false,DefaultTimeout=3}.ToString());
        try
        {
            db.Open();
            var version=Convert.ToInt64(Scalar("PRAGMA user_version;"),CultureInfo.InvariantCulture);
            bool existingV1=version==1;
            bool existingV2=version==2;
            // Refuse an unknown schema before changing its journal settings or contents.
            bool existingV3=version==3;
            bool existingV4=version==4;
            if(version>5)throw new InvalidOperationException("Bu veri tabanı daha yeni bir Relios sürümüne ait. Eski sürümle açılmadı.");
            Exec("PRAGMA busy_timeout=3000; PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
            if(version==0)
            {
                using var tx=db.BeginTransaction();
                Exec("""
                    CREATE TABLE reminders(id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, notes TEXT NOT NULL, category TEXT NOT NULL,
                      priority TEXT NOT NULL, anchor TEXT NOT NULL, due TEXT NOT NULL, snooze TEXT, repeat INTEGER NOT NULL,
                      interval INTEGER NOT NULL CHECK(interval BETWEEN 1 AND 365), sound INTEGER NOT NULL, state INTEGER NOT NULL,
                      deleted INTEGER NOT NULL DEFAULT 0);
                    CREATE TABLE history(id INTEGER PRIMARY KEY,title TEXT NOT NULL,action TEXT NOT NULL,at TEXT NOT NULL);
                    CREATE TABLE settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
                    PRAGMA user_version=1;
                    """,tx);tx.Commit();version=1;
            }
            if(version==1)
            {
                // Preserve the previous schema before any upgrade of an existing database.
                if(existingV1)
                    Backup(Path.Combine(Path.GetDirectoryName(this.file)!,"Backups","Before-v2-"+Guid.NewGuid().ToString("N")+".db"));
                using var tx=db.BeginTransaction();
                Exec("""
                    ALTER TABLE reminders ADD COLUMN scheduled INTEGER NOT NULL DEFAULT 1;
                    ALTER TABLE reminders ADD COLUMN weekmask INTEGER NOT NULL DEFAULT 62;
                    ALTER TABLE reminders ADD COLUMN end_date TEXT;
                    ALTER TABLE reminders ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0;
                    UPDATE reminders SET scheduled=0 WHERE state=2;
                    CREATE TABLE pending(id INTEGER PRIMARY KEY AUTOINCREMENT,reminder_id INTEGER NOT NULL REFERENCES reminders(id) ON DELETE CASCADE,
                      scheduled_wall TEXT NOT NULL, available_at TEXT NOT NULL,snoozed INTEGER NOT NULL DEFAULT 0,
                      UNIQUE(reminder_id,scheduled_wall));
                    CREATE INDEX pending_available ON pending(available_at);
                    CREATE INDEX reminder_due ON reminders(state,deleted,scheduled,due);
                    PRAGMA user_version=2;
                    """,tx);tx.Commit();version=2;
            }
            if(version==2)
            {
                if(existingV2)
                    Backup(Path.Combine(Path.GetDirectoryName(this.file)!,"Backups","Before-v3-"+Guid.NewGuid().ToString("N")+".db"));
                using var tx=db.BeginTransaction();
                Exec("""
                    ALTER TABLE reminders ADD COLUMN exceptions TEXT NOT NULL DEFAULT '';
                    ALTER TABLE pending ADD COLUMN shown_at TEXT;
                    """,tx);
                CreateNotesSchema(tx);
                Exec("PRAGMA user_version=3;",tx);
                tx.Commit();version=3;
            }
            if(version==3)
            {
                if(existingV3) Backup(Path.Combine(Path.GetDirectoryName(this.file)!,"Backups","Before-v4-"+Guid.NewGuid().ToString("N")+".db"));
                using var tx=db.BeginTransaction();
                Exec("""
                    ALTER TABLE reminders ADD COLUMN after_completion INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE reminders ADD COLUMN day_only INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE reminders ADD COLUMN day_alert INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE reminders ADD COLUMN lead_days TEXT NOT NULL DEFAULT '';
                    ALTER TABLE reminders ADD COLUMN linked_note INTEGER REFERENCES notes(id) ON DELETE SET NULL;
                    ALTER TABLE pending ADD COLUMN moved INTEGER NOT NULL DEFAULT 0;
                    CREATE TABLE lead_alerts(id INTEGER PRIMARY KEY AUTOINCREMENT,reminder_id INTEGER NOT NULL REFERENCES reminders(id) ON DELETE CASCADE,occurrence TEXT NOT NULL,days INTEGER NOT NULL,available_at TEXT NOT NULL,dismissed INTEGER NOT NULL DEFAULT 0,shown_at TEXT,UNIQUE(reminder_id,occurrence,days));
                    CREATE TABLE category_pauses(category TEXT PRIMARY KEY,start_day TEXT NOT NULL,resume_day TEXT NOT NULL);
                    PRAGMA user_version=4;
                    """,tx);
                tx.Commit();version=4;
            }
            if(version==4)
            {
                if(existingV4) Backup(Path.Combine(Path.GetDirectoryName(this.file)!,"Backups","Before-v5-"+Guid.NewGuid().ToString("N")+".db"));
                using var tx=db.BeginTransaction();
                Exec("""
                    ALTER TABLE category_pauses ADD COLUMN started_at TEXT;
                    PRAGMA user_version=5;
                    """,tx);
                tx.Commit();
            }
        }
        catch{db.Dispose();throw;}
    }
    private SqliteCommand Command(string sql,SqliteTransaction? tx=null,params (string,object?)[] args)
    {
        var c=db.CreateCommand();c.CommandText=sql;c.Transaction=tx;
        foreach(var (key,value) in args)c.Parameters.AddWithValue(key,value??DBNull.Value);return c;
    }
    private int Exec(string sql,SqliteTransaction? tx=null,params (string,object?)[] args){using var c=Command(sql,tx,args);return c.ExecuteNonQuery();}
    private object? Scalar(string sql,SqliteTransaction? tx=null,params (string,object?)[] args){using var c=Command(sql,tx,args);return c.ExecuteScalar();}
    private List<Reminder> ReadReminders(string where="",SqliteTransaction? tx=null,params (string,object?)[] args)
    {
        using var c=Command("SELECT "+Columns+" FROM reminders "+where+" ORDER BY id;",tx,args);
        using var d=c.ExecuteReader();var list=new List<Reminder>();
        while(d.Read())list.Add(ReadReminder(d));
        return list;
    }

    private static Reminder ReadReminder(SqliteDataReader d) =>
        new Reminder{Id=d.GetInt64(0),Title=d.GetString(1),Notes=d.GetString(2),Category=d.GetString(3),Priority=d.GetString(4),
            Anchor=ReadWall(d.GetString(5)),Due=ReadWall(d.GetString(6)),SnoozeUntil=d.IsDBNull(7)?null:ReadUtc(d.GetString(7)),
            Repeat=(RepeatKind)d.GetInt32(8),Interval=d.GetInt32(9),Sound=d.GetBoolean(10),State=(ReminderState)d.GetInt32(11),Deleted=d.GetBoolean(12),
            Scheduled=d.GetBoolean(13),WeekMask=d.GetInt32(14),EndDate=d.IsDBNull(15)?null:ReadWall(d.GetString(15)),Pinned=d.GetBoolean(16),Exceptions=d.GetString(17),AfterCompletion=d.GetBoolean(18),DayOnly=d.GetBoolean(19),DayAlert=d.GetBoolean(20),LeadDays=d.GetString(21),LinkedNote=d.IsDBNull(22)?null:d.GetInt64(22)};
    private List<PendingAlarm> ReadPending(string where="",SqliteTransaction? tx=null,params (string,object?)[] args)
    {
        using var c=Command(PendingSql+" "+where+" ORDER BY p.available_at,p.id;",tx,args);using var d=c.ExecuteReader();var list=new List<PendingAlarm>();
        while(d.Read())list.Add(new(d.GetInt64(0),d.GetInt64(1),d.GetString(2),d.GetString(3),d.GetString(4),d.GetString(5),ReadWall(d.GetString(6)),ReadUtc(d.GetString(7)),d.GetBoolean(8),d.GetBoolean(9),0,d.GetBoolean(10),d.GetBoolean(11),d.IsDBNull(12)?null:d.GetInt64(12)));
        return list;
    }
    public ReminderSnapshot Snapshot(){lock(gate)return new(ReadReminders(),ReadPending());}
    public List<Reminder> Load(){lock(gate)return ReadReminders();}
    public Reminder? Get(long id){lock(gate)return ReadReminders("WHERE id=$id",null,("$id",id)).SingleOrDefault();}
    private void HistoryAdd(string title,string action,DateTimeOffset at,SqliteTransaction tx)
    {
        Exec("INSERT INTO history(title,action,at) VALUES($t,$a,$d);",tx,("$t",title),("$a",action),("$d",Utc(at)));
        // Keep at most 5,000 entries. The primary-key cutoff makes pruning bounded and cheap.
        Exec("DELETE FROM history WHERE id <= (SELECT id FROM history ORDER BY id DESC LIMIT 1 OFFSET 5000);",tx);
    }
    private long Write(Reminder r,SqliteTransaction tx)
    {
        Schedule.Validate(r);
        var fields=new (string,object?)[]{("$title",r.Title),("$notes",r.Notes),("$category",r.Category),("$priority",r.Priority),
            ("$anchor",Wall(r.Anchor)),("$due",Wall(r.Due)),("$snooze",r.SnoozeUntil is DateTimeOffset s?Utc(s):null),
            ("$repeat",(int)r.Repeat),("$interval",r.Interval),("$sound",r.Sound?1:0),("$state",(int)r.State),("$deleted",r.Deleted?1:0),
            ("$scheduled",r.Scheduled?1:0),("$mask",r.WeekMask),("$end",r.EndDate is DateTime e?Wall(e):null),("$pinned",r.Pinned?1:0),("$exceptions",r.Exceptions),("$after",r.AfterCompletion),("$day",r.DayOnly),("$alert",r.DayAlert),("$leads",r.LeadDays),("$note",r.LinkedNote)};
        if(r.Id==0)
        {
            Exec("INSERT INTO reminders(title,notes,category,priority,anchor,due,snooze,repeat,interval,sound,state,deleted,scheduled,weekmask,end_date,pinned,exceptions,after_completion,day_only,day_alert,lead_days,linked_note) VALUES($title,$notes,$category,$priority,$anchor,$due,$snooze,$repeat,$interval,$sound,$state,$deleted,$scheduled,$mask,$end,$pinned,$exceptions,$after,$day,$alert,$leads,$note);",tx,fields);
            return Convert.ToInt64(Scalar("SELECT last_insert_rowid();",tx),CultureInfo.InvariantCulture);
        }
        if(Exec("UPDATE reminders SET title=$title,notes=$notes,category=$category,priority=$priority,anchor=$anchor,due=$due,snooze=$snooze,repeat=$repeat,interval=$interval,sound=$sound,state=$state,deleted=$deleted,scheduled=$scheduled,weekmask=$mask,end_date=$end,pinned=$pinned,exceptions=$exceptions,after_completion=$after,day_only=$day,day_alert=$alert,lead_days=$leads,linked_note=$note WHERE id=$id;",tx,[..fields,("$id",r.Id)])!=1)
            throw new InvalidOperationException("Hatırlatma bulunamadı.");
        return r.Id;
    }
    // Full edits are optimistic: a background occurrence must never be overwritten by a stale editor.
    public long Save(Reminder r,string? action=null,Reminder? expected=null,bool resetPending=false)
    {
        if(expected!=null && (r.Id==0 || expected.Id!=r.Id))throw new ArgumentException("Düzenlenen hatırlatma eşleşmiyor.");
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            if(expected!=null&&ReadReminders("WHERE id=$id",tx,("$id",expected.Id)).SingleOrDefault()!=expected)
                throw new InvalidOperationException("Hatırlatma düzenleme sırasında değişti. Pencereyi kapatıp yeniden aç.");
            long id=Write(r,tx);
            if(expected!=null && r.LeadDays!=expected.LeadDays)
                Exec("DELETE FROM lead_alerts WHERE reminder_id=$id AND instr(',' || $list || ',', ',' || days || ',')=0",tx,("$id",id),("$list",r.LeadDays));
            if(resetPending) { Exec("DELETE FROM pending WHERE reminder_id=$id; DELETE FROM lead_alerts WHERE reminder_id=$id;",tx,("$id",id)); }
            if(action!=null)HistoryAdd(r.Title,action,DateTimeOffset.UtcNow,tx);
            tx.Commit();return id;
        }
    }
    public (Reminder Before,Reminder After) ChangeState(long id,ReminderState state,bool? deleted=null,Reminder? expected=null)
    {
        lock(gate)
        {
            using var tx=db.BeginTransaction();var r=ReadReminders("WHERE id=$id",tx,("$id",id)).SingleOrDefault()??throw new InvalidOperationException("Hatırlatma bulunamadı.");
            if(expected!=null && expected!=r)throw new InvalidOperationException("Hatırlatma değişti. Listeyi yenileyip yeniden dene.");
            // An explicit pause replaces the temporary pause introduced by a full restore.
            if (!deleted.HasValue && state == ReminderState.Paused)
                Exec("DELETE FROM settings WHERE key=$key",tx,("$key",RestorePausePrefix+id.ToString(CultureInfo.InvariantCulture)));
            // Trash/restore changes visibility only; it must not overwrite a concurrent completion.
            var updated=r with{State=deleted.HasValue?r.State:state,Deleted=deleted??r.Deleted};Write(updated,tx);
            HistoryAdd(r.Title,deleted==true?"Çöp kutusuna taşındı":deleted==false?"Geri yüklendi":state==ReminderState.Paused?"Duraklatıldı":"Etkinleştirildi",DateTimeOffset.UtcNow,tx);tx.Commit();
            return (r,updated);
        }
    }

    public void UndoState(Reminder before,Reminder after)
    {
        if(before.Id==0 || before.Id!=after.Id)throw new ArgumentException("Geri alınacak işlem geçersiz.");
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            var current=ReadReminders("WHERE id=$id",tx,("$id",after.Id)).SingleOrDefault();
            if(current is null || current!=after)throw new InvalidOperationException("Hatırlatma bu işlemden sonra değişti; eski durum üzerine yazılmadı.");
            Write(current with{State=before.State,Deleted=before.Deleted},tx);
            HistoryAdd(current.Title,"Durum değişikliği geri alındı",DateTimeOffset.UtcNow,tx);
            tx.Commit();
        }
    }
    public void SetPinned(long id,bool pinned){lock(gate)Exec("UPDATE reminders SET pinned=$p WHERE id=$id;",null,("$p",pinned?1:0),("$id",id));}

    // Called only by the background worker. A pending alarm is created and the next calendar
    // occurrence advanced in the same commit. Snoozes live independently in the pending table.
    public bool GenerateDue(DateTimeOffset now,TimeZoneInfo zone)
    {
        lock(gate)
        {
            var local=TimeZoneInfo.ConvertTime(now,zone).DateTime;
            // A one-day lookahead also covers repeated local hours / time-zone changes.
            var horizon=local.Year>=9999?DateTime.MaxValue:local.AddDays(1);
            // Reserve the writer before reading the schedule, including across separate Store instances.
            using var tx=db.BeginTransaction();
            bool changed=ResumeCategories(now,zone,tx);
            var due=ReadReminders("WHERE state=0 AND deleted=0 AND category NOT IN (SELECT category FROM category_pauses) AND ((scheduled=1 AND due<=$limit) OR snooze IS NOT NULL)",tx,("$limit",Wall(horizon)))
                .Where(r=>r.SnoozeUntil.HasValue||(r.Scheduled&&Schedule.ToUtc(r.Due,zone)<=now)).ToList();
            foreach(var r in due)
            {
                var available=r.SnoozeUntil??Schedule.ToUtc(r.Due,zone);
                // One unacknowledged ready alarm per series is enough; missed cycles are coalesced.
                // A future snooze remains independent, so the next ordinary occurrence can still appear.
                long ready=Convert.ToInt64(Scalar("SELECT COUNT(*) FROM pending WHERE reminder_id=$id AND available_at<=$now AND snoozed=0 AND moved=0;",tx,("$id",r.Id),("$now",Utc(now))),CultureInfo.InvariantCulture);
                bool calendarDayTask=r.DayOnly && !r.DayAlert && !r.AfterCompletion && r.Repeat!=RepeatKind.Once;
                if(ready==0 || r.SnoozeUntil.HasValue || (calendarDayTask && r.Due.Date==local.Date))
                    QueueOccurrence(r,r.Due,available,r.SnoozeUntil.HasValue,now,tx);
                // Keep today's actionable task even if an older day is still outstanding.
                // On a late restart, use the series rule rather than replaying every missed day.
                if(calendarDayTask && r.Due.Date<local.Date)
                {
                    var midnight=Schedule.ToUtc(local.Date,zone);
                    var today=Schedule.NextAfter(r,midnight.AddTicks(-1),zone);
                    if(today is {} date && date.Date==local.Date && Schedule.ToUtc(date,zone)<=now)
                        QueueOccurrence(r,date,Schedule.ToUtc(date,zone),false,now,tx);
                }
                var next=r.AfterCompletion?null:Schedule.NextAfter(r,now,zone);
                Write(r with{Due=next??r.Due,Scheduled=next.HasValue,SnoozeUntil=null},tx);
            }
            changed |= UpdateLeads(now,zone,tx);
            tx.Commit();return changed || due.Count>0;
        }
    }
    private void QueueOccurrence(Reminder r,DateTime wall,DateTimeOffset at,bool snoozed,DateTimeOffset now,SqliteTransaction tx)
    {
        int inserted=Exec("INSERT OR IGNORE INTO pending(reminder_id,scheduled_wall,available_at,snoozed) VALUES($id,$wall,$at,$s);",tx,("$id",r.Id),("$wall",Wall(wall)),("$at",Utc(at)),("$s",snoozed));
        if(inserted==1)HistoryAdd(r.Title,now-at>TimeSpan.FromMinutes(1)?"Gecikmiş alarm kuyruğa alındı":"Alarm kuyruğa alındı",now,tx);
    }
    private const string ReadyPending = "r.state=0 AND r.deleted=0 AND (r.day_only=0 OR r.day_alert=1) AND r.category NOT IN (SELECT category FROM category_pauses) AND p.available_at<=$now";
    public List<PendingAlarm> Ready(DateTimeOffset now){
        lock(gate)return ReadPending("WHERE "+ReadyPending,null,("$now",Utc(now)))
            .Concat(ReadyLeads(now)).OrderBy(p=>p.AvailableAt).ThenBy(p=>p.Id).ToList();
    }

    // Audit actual visible delivery separately from scheduling. Repeated UI updates are idempotent.
    public int RecordShown(IReadOnlyList<PendingAlarm> alarms,DateTimeOffset now)
    {
        lock(gate)
        {
            using var tx=db.BeginTransaction();int count=0;
            foreach(var alarm in alarms)
            {
                if(alarm.Id<0)
                {
                    if(Exec("UPDATE lead_alerts SET shown_at=$at WHERE id=$id AND shown_at IS NULL",tx,("$id",-alarm.Id),("$at",Utc(now)))==1)
                    { HistoryAdd(alarm.Title,"Ön uyarı gösterildi",now,tx);count++; }
                    continue;
                }
                int changed=Exec("UPDATE pending SET shown_at=$now WHERE id=$id AND available_at=$at AND available_at<=$now AND shown_at IS NULL AND EXISTS(SELECT 1 FROM reminders r WHERE r.id=pending.reminder_id AND r.state=0 AND r.deleted=0);",tx,("$id",alarm.Id),("$at",Utc(alarm.AvailableAt)),("$now",Utc(now)));
                if(changed==1){HistoryAdd(alarm.Title,"Alarm penceresinde gösterildi",now,tx);count++;}
            }
            tx.Commit();return count;
        }
    }
    public void Act(long pendingId,AlarmAction action,DateTimeOffset now,DateTimeOffset? until=null,TimeZoneInfo? zone=null,PendingAlarm? expected=null,bool requireReady=false)
    {
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            if(pendingId<0)
            {
                if(expected!=null && ReadyLeads(now,tx,-pendingId).SingleOrDefault()!=expected)
                    throw new InvalidOperationException("Ön uyarı değişti veya artık etkin değil.");
                if(action==AlarmAction.Snooze && (until==null || until<=now))throw new ArgumentException("Gelecekte bir zaman seç.");
                var sql=action==AlarmAction.Snooze ? "UPDATE lead_alerts SET available_at=$at,shown_at=NULL WHERE id=$id AND dismissed=0"
                    : "UPDATE lead_alerts SET dismissed=1 WHERE id=$id AND dismissed=0";
                if(Exec(sql,tx,("$id",-pendingId),("$at",Utc(until??now)))!=1)throw new InvalidOperationException("Ön uyarı artık etkin değil.");
                tx.Commit();return;
            }
            // A card can outlive its delivery eligibility. Main-list commands can also target future or silent tasks.
            var p = requireReady
                ? ReadPending("WHERE p.id=$id AND "+ReadyPending,tx,("$id",pendingId),("$now",Utc(now))).SingleOrDefault()
                : ReadPending("WHERE p.id=$id AND r.state=0 AND r.deleted=0",tx,("$id",pendingId)).SingleOrDefault();
            if(p==null || (expected!=null && expected!=p))throw new InvalidOperationException("Alarm değişti veya artık etkin değil.");
            var before=ReadReminders("WHERE id=$id",tx,("$id",p.ReminderId)).Single();
            Completion? undo=null;
            var priorLeads=action==AlarmAction.Complete?OccurrenceLeads(p.ReminderId,p.ScheduledWall,tx):[];
            if(!Enum.IsDefined(action))throw new ArgumentOutOfRangeException(nameof(action));
            if(action==AlarmAction.Snooze)
            {
                if(until is not DateTimeOffset target||target<=now||target.Year>9998)throw new ArgumentException("Erteleme zamanı gelecekte olmalı.");
                Exec("UPDATE pending SET available_at=$at,snoozed=1,shown_at=NULL WHERE id=$id;",tx,("$at",Utc(target)),("$id",pendingId));
                HistoryAdd(p.Title,"Ertelendi: "+target.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),now,tx);
            }
            else
            {
                Exec("DELETE FROM pending WHERE id=$id;",tx,("$id",pendingId));
                long? createdPending=null;
                if(before.AfterCompletion) createdPending=AdvanceAfterCompletion(before,now,zone??TimeZoneInfo.Local,tx);
                else Exec("UPDATE reminders SET state=2 WHERE id=$id AND scheduled=0 AND NOT EXISTS(SELECT 1 FROM pending WHERE reminder_id=$id);",tx,("$id",p.ReminderId));
                Exec("DELETE FROM lead_alerts WHERE reminder_id=$id AND occurrence=$wall",tx,("$id",p.ReminderId),("$wall",Wall(p.ScheduledWall)));
                if(action==AlarmAction.Complete)undo=Capture(before,p,tx,priorLeads,createdPending);
                HistoryAdd(p.Title,action==AlarmAction.Skip?"Atlandı":"Tamamlandı",now,tx);
            }
            tx.Commit();lastCompletion=undo;
        }
    }
    public void Finish(long id,bool skip,DateTimeOffset now,TimeZoneInfo zone,OccurrenceTarget? displayed=null)
    {
        lock(gate)
        {
            using var tx=db.BeginTransaction();var r=ReadReminders("WHERE id=$id AND deleted=0 AND state=0",tx,("$id",id)).SingleOrDefault()??throw new InvalidOperationException("Hatırlatma etkin değil.");
            var p=ResolveOccurrence(r,displayed,zone,tx);
            if(p!=null){tx.Rollback();tx.Dispose();Act(p.Id,skip?AlarmAction.Skip:AlarmAction.Complete,now,zone:zone,expected:p);return;}
            var priorLeads=skip?[]:OccurrenceLeads(id,r.Due,tx);
            long? createdPending=null;
            if(r.AfterCompletion)createdPending=AdvanceAfterCompletion(r,now,zone,tx);
            else
            {
                var next=Schedule.NextAfter(r,now,zone);
                bool remains=next.HasValue || Convert.ToInt32(Scalar("SELECT EXISTS(SELECT 1 FROM pending WHERE reminder_id=$id)",tx,("$id",id)))!=0;
                Write(r with{Due=next??r.Due,Scheduled=next.HasValue,State=remains?ReminderState.Active:ReminderState.Completed,SnoozeUntil=null},tx);
            }
            Exec("DELETE FROM lead_alerts WHERE reminder_id=$id AND occurrence=$wall",tx,("$id",r.Id),("$wall",Wall(r.Due)));
            var undo=skip?null:Capture(r,null,tx,priorLeads,createdPending);
            HistoryAdd(r.Title,skip?"Atlandı":"Tamamlandı",now,tx);tx.Commit();lastCompletion=undo;
        }
    }
    public void Purge(long id){lock(gate)Exec("DELETE FROM reminders WHERE id=$id AND deleted=1;",null,("$id",id));}
    public List<HistoryEntry> History()
    {
        lock(gate){using var c=Command("SELECT title,action,at FROM history ORDER BY id DESC LIMIT 1000;");using var d=c.ExecuteReader();var list=new List<HistoryEntry>();while(d.Read())list.Add(new(d.GetString(0),d.GetString(1),ReadUtc(d.GetString(2))));return list;}
    }
    public string Setting(string key,string fallback)
    {
        lock(gate)
        {
            var value=Scalar("SELECT value FROM settings WHERE key=$k;",null,("$k",key)) as string;
            return value!=null && Preferences.IsValid(key,value)?value:Preferences.Defaults.GetValueOrDefault(key,fallback);
        }
    }
    public void SetSetting(string key,string value)
    {
        Preferences.Validate(key,value);
        lock(gate)Exec("INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;",null,("$k",key),("$v",value));
    }
    public void SetSettings(IReadOnlyDictionary<string,string> values)
    {
        foreach(var (key,value) in values)Preferences.Validate(key,value);
        lock(gate){using var tx=db.BeginTransaction();foreach(var (k,v) in values)Exec("INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;",tx,("$k",k),("$v",v));tx.Commit();}
    }
    public void ResetPreferences()=>SetSettings(Preferences.Defaults);
    public void Dispose(){CancelAndWaitForBackups();lock(gate)db.Dispose();}
}
