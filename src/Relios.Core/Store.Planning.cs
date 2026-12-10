using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;

namespace Relios.Core;

public sealed record CategoryPause(string Category,DateTime Start,DateTime Resume,DateTimeOffset? StartedAt=null);

public sealed partial class Store
{
    // These temporary keys identify only reminders paused by recovery during an existing category break.
    internal const string RestorePausePrefix = "relios_restore_category/";
    private List<CategoryPause> ReadPauses(SqliteTransaction? tx=null)
    {
        using var cmd=Command("SELECT category,start_day,resume_day,started_at FROM category_pauses ORDER BY category",tx);
        using var rows=cmd.ExecuteReader();
        var result=new List<CategoryPause>();
        while(rows.Read()) result.Add(new(rows.GetString(0),ReadWall(rows.GetString(1)),ReadWall(rows.GetString(2)),rows.IsDBNull(3)?null:ReadUtc(rows.GetString(3))));
        return result;
    }
    public List<CategoryPause> CategoryPauses(){lock(gate)return ReadPauses();}

    public void PauseCategory(string category,DateTime resume,DateTimeOffset now,TimeZoneInfo zone)
    {
        var today=TimeZoneInfo.ConvertTime(now,zone).Date;
        if(string.IsNullOrWhiteSpace(category)||category.Length>80||resume.Date<=today||resume.Year>9998)
            throw new ArgumentException("Kategori ve gelecekte bir dönüş günü seç.");
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            ResumeCategories(now,zone,tx);
            Exec("INSERT INTO category_pauses(category,start_day,resume_day,started_at) VALUES($c,$start,$end,$at) ON CONFLICT(category) DO UPDATE SET resume_day=excluded.resume_day",tx,
                ("$c",category),("$start",Wall(today)),("$end",Wall(resume.Date)),("$at",Utc(now)));
            HistoryAdd(category,"Kategoriye ara verildi · dönüş "+resume.ToString("dd.MM.yyyy"),now,tx);
            tx.Commit();
        }
    }

    internal int CountOverdueAfterBreaks(DateTimeOffset now,TimeZoneInfo zone,CancellationToken token)
    {
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            // Project each break at its own return boundary, even when that boundary is in the future.
            // Disposing this uncommitted transaction restores the exact previewed data.
            ResumeCategories(now,zone,tx,projectAll:true,token:token);
            var pending=new HashSet<long>();
            using(var command=Command("SELECT reminder_id,available_at FROM pending",tx))
            using(var rows=command.ExecuteReader())
                while(rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if(ReadUtc(rows.GetString(1))<=now) pending.Add(rows.GetInt64(0));
                }
            return ReadReminders("WHERE state=0 AND deleted=0",tx).Count(r =>
                pending.Contains(r.Id) || (r.SnoozeUntil is {} at ? at<=now : r.Scheduled && Schedule.ToUtc(r.Due,zone)<=now));
        }
    }

    private bool ResumeCategories(DateTimeOffset now,TimeZoneInfo zone,SqliteTransaction tx,bool projectAll=false,CancellationToken token=default)
    {
        var today=TimeZoneInfo.ConvertTime(now,zone).Date;
        bool changed=false;
        foreach(var pause in ReadPauses(tx).Where(p=>projectAll || p.Resume<=today))
        {
            var boundary=Schedule.ToUtc(pause.Resume,zone);
            // Version 4 kept only the start date. Preserve pending alarms on that whole
            // first day rather than guessing which had been delivered before the pause.
            var started=pause.StartedAt ?? Schedule.ToUtc(pause.Start.AddDays(1),zone);
            const string affected = """
                WHERE category=$c AND deleted=0 AND repeat<>0 AND
                (state=0 OR (state=1 AND EXISTS (SELECT 1 FROM settings
                    WHERE key=$prefix || reminders.id AND value=$c)))
                """;
            foreach(var r in ReadReminders(affected,tx,("$c",pause.Category),("$prefix",RestorePausePrefix)))
            {
                token.ThrowIfCancellationRequested();
                if(r.Scheduled && r.Due<pause.Resume)
                {
                    var next=Schedule.NextAfter(r,boundary.AddTicks(-1),zone);
                    Write(r with{Due=next??r.Due,Scheduled=next.HasValue},tx);
                }
                Exec("DELETE FROM pending WHERE reminder_id=$id AND available_at >= $start AND available_at < $end",tx,
                    ("$id",r.Id),("$start",Utc(started)),("$end",Utc(boundary)));
                var current=ReadReminders("WHERE id=$id",tx,("$id",r.Id)).Single();
                if(current.AfterCompletion&&!current.Scheduled&&Convert.ToInt32(Scalar("SELECT COUNT(*) FROM pending WHERE reminder_id=$id",tx,("$id",r.Id)))==0)
                    AdvanceAfterCompletion(current,boundary,zone,tx);
                else Exec("UPDATE reminders SET state=2 WHERE id=$id AND scheduled=0 AND NOT EXISTS(SELECT 1 FROM pending WHERE reminder_id=$id)",tx,("$id",r.Id));
            }
            Exec("DELETE FROM settings WHERE key GLOB $pattern AND value=$c",tx,("$pattern",RestorePausePrefix+"*"),("$c",pause.Category));
            Exec("DELETE FROM category_pauses WHERE category=$c",tx,("$c",pause.Category));
            HistoryAdd(pause.Category,"Kategori yeniden etkin",now,tx);
            changed=true;
        }
        return changed;
    }

    // Returns a newly queued occurrence only when the wall clock cannot identify its UTC instant.
    private long? AdvanceAfterCompletion(Reminder r,DateTimeOffset completed,TimeZoneInfo zone,SqliteTransaction tx)
    {
        var local=TimeZoneInfo.ConvertTime(completed,zone).DateTime;
        var anchor=r.Repeat is RepeatKind.Minutes or RepeatKind.Hours ? local : local.Date.Add(r.Anchor.TimeOfDay);
        if(r.EndDate is {} end && anchor.Date>end.Date)
        {
            Write(r with{Scheduled=false,State=ReminderState.Completed},tx);
            return null;
        }
        var basis=r with{Anchor=anchor,Due=anchor};
        DateTime? next;
        if (r.Repeat is RepeatKind.Minutes or RepeatKind.Hours)
        {
            var delay = r.Repeat == RepeatKind.Minutes ? TimeSpan.FromMinutes(r.Interval) : TimeSpan.FromHours(r.Interval);
            var at = completed.ToUniversalTime().Add(delay);
            var wall = TimeZoneInfo.ConvertTime(at,zone).DateTime;
            if (wall.Year>9998 || (r.EndDate is {} last && wall.Date>last.Date))
                next=null;
            else if (Schedule.ParseExceptions(r.Exceptions).Contains(wall.Date))
                next=Schedule.NextAfter(basis,Schedule.ToUtc(wall.Date.AddDays(1).AddTicks(-1),zone),zone);
            else if (Schedule.ToUtc(wall,zone)!=at || wall<anchor)
            {
                // In the second copy of a repeated hour store the precise instant in the existing queue.
                // Ordinary dates can continue to follow the computer's local time zone.
                Write(basis with{Scheduled=false},tx);
                Exec("INSERT INTO pending(reminder_id,scheduled_wall,available_at) VALUES($id,$wall,$at)",tx,
                    ("$id",r.Id),("$wall",Wall(wall)),("$at",Utc(at)));
                return Convert.ToInt64(Scalar("SELECT last_insert_rowid()",tx),CultureInfo.InvariantCulture);
            }
            else next=wall;
        }
        else next=Schedule.NextAfter(basis,Schedule.ToUtc(anchor,zone),zone);
        Write(next.HasValue ? basis with{Due=next.Value,Scheduled=true}
                            : r with{Scheduled=false,State=ReminderState.Completed},tx);
        return null;
    }

    public void MoveOccurrence(Reminder expected,DateTime target,DateTimeOffset now,TimeZoneInfo zone,OccurrenceTarget? displayed=null)
    {
        bool untimed = expected.DayOnly && !expected.DayAlert;
        if (untimed) target = target.Date;
        if (target.Year > 9998) throw new ArgumentException("Geçerli bir tarih seç.");
        var available = Schedule.ToUtc(target,zone);
        if (untimed && target < TimeZoneInfo.ConvertTime(now,zone).Date)
            throw new ArgumentException("Bugünü veya daha ileri bir tarihi seç.");
        if (!untimed && available <= now) throw new ArgumentException("Gelecekte bir tarih seç.");
        lock(gate)
        {
            using var tx=db.BeginTransaction();
            var r=ReadReminders("WHERE id=$id",tx,("$id",expected.Id)).SingleOrDefault();
            if(r is null || r!=expected || r.Deleted || r.State!=ReminderState.Active)
                throw new InvalidOperationException("Hatırlatma değişti. Listeyi yenile.");
            var selected=ResolveOccurrence(r,displayed,zone,tx);
            var original=r.Due;
            if(selected is {} alarm)
            {
                original=alarm.ScheduledWall;
                Exec("""
                    UPDATE pending SET available_at=$at,moved=1,snoozed=0,shown_at=NULL
                    WHERE id=$id
                    """,tx,("$at",Utc(available)),("$id",alarm.Id));
            }
            else
            {
                var next=r.AfterCompletion?null:Schedule.NextAfter(r,Schedule.ToUtc(r.Due,zone),zone);
                Exec("INSERT INTO pending(reminder_id,scheduled_wall,available_at,moved) VALUES($id,$wall,$at,1)",tx,
                    ("$id",r.Id),("$wall",Wall(original)),("$at",Utc(available)));
                Write(r with{Due=next??r.Due,Scheduled=next.HasValue},tx);
            }
            Exec("DELETE FROM lead_alerts WHERE reminder_id=$id AND occurrence=$wall",tx,("$id",r.Id),("$wall",Wall(original)));
            HistoryAdd(r.Title,"Yalnız bu tarih taşındı: "+target.ToString("dd.MM.yyyy HH:mm"),now,tx);
            tx.Commit();
        }
    }

    // A null result denotes the ordinary scheduled occurrence. Never silently retarget a stale dialog.
    private PendingAlarm? ResolveOccurrence(Reminder r,OccurrenceTarget? displayed,TimeZoneInfo zone,SqliteTransaction tx)
    {
        var pending=ReadPending("WHERE p.reminder_id=$id",tx,("$id",r.Id));
        var target=displayed ?? OccurrenceTarget.First(r,pending,zone);
        if(target?.ReminderId==r.Id)
        {
            if(target!.PendingId is {} id)
            {
                var alarm=pending.FirstOrDefault(p=>p.Id==id && p.AvailableAt==target.At);
                if(alarm!=null)return alarm;
            }
            else if(r.Scheduled && Schedule.ToUtc(r.Due,zone)==target.At)return null;
        }
        throw new InvalidOperationException("Seçilen tarih değişti. Listeyi yenileyip yeniden seç.");
    }

    private List<PendingAlarm> ReadyLeads(DateTimeOffset now,SqliteTransaction? tx=null,long? leadId=null)
    {
        using var cmd=Command("""
            SELECT a.id,r.id,r.title,r.notes,r.category,r.priority,a.occurrence,a.available_at,r.sound,a.days,r.linked_note,p.available_at
            FROM lead_alerts a JOIN reminders r ON r.id=a.reminder_id
            LEFT JOIN pending p ON p.reminder_id=r.id AND p.scheduled_wall=a.occurrence AND (p.moved=1 OR r.after_completion=1)
            WHERE r.state=0 AND r.deleted=0 AND a.dismissed=0 AND a.available_at<=$now
            AND (p.id IS NULL OR p.snoozed=0)
            AND r.category NOT IN (SELECT category FROM category_pauses)
            AND ($id IS NULL OR a.id=$id)
            """,tx,("$now",Utc(now)),("$id",leadId));
        using var rows=cmd.ExecuteReader();
        var list=new List<PendingAlarm>();
        while(rows.Read())list.Add(new(-rows.GetInt64(0),rows.GetInt64(1),rows.GetString(2),rows.GetString(3),rows.GetString(4),
            rows.GetString(5),rows.IsDBNull(11)?ReadWall(rows.GetString(6)):ReadUtc(rows.GetString(11)).LocalDateTime,ReadUtc(rows.GetString(7)),rows.GetBoolean(8),false,rows.GetInt32(9),LinkedNote:rows.IsDBNull(10)?null:rows.GetInt64(10)));
        return list;
    }

    private bool UpdateLeads(DateTimeOffset now,TimeZoneInfo zone,SqliteTransaction tx)
    {
        bool changed=false;
        foreach(var r in ReadReminders("WHERE lead_days<>'' AND state=0 AND deleted=0 AND category NOT IN (SELECT category FROM category_pauses)",tx))
        {
            var occurrences=new List<(DateTime Key,DateTime Wall)>();
            if(r.Scheduled && Schedule.ToUtc(r.Due,zone)>now) occurrences.Add((r.Due,r.Due));
            foreach(var pending in ReadPending("WHERE p.reminder_id=$id AND (p.moved=1 OR r.after_completion=1) AND p.snoozed=0 AND p.available_at>$now",tx,("$id",r.Id),("$now",Utc(now))))
                occurrences.Add((pending.ScheduledWall,TimeZoneInfo.ConvertTime(pending.AvailableAt,zone).DateTime));
            foreach(var (key,wall) in occurrences)
            {
                foreach(var days in r.LeadDays.Split(',').Select(d=>int.Parse(d,CultureInfo.InvariantCulture)))
                {
                    var at=Schedule.ToUtc(wall.AddDays(-days),zone);
                    if(at>now) continue;
                    // On a late start, show the closest applicable warning only.
                    changed |= Exec("UPDATE lead_alerts SET dismissed=1 WHERE reminder_id=$id AND occurrence=$key AND days>$days AND dismissed=0",tx,
                        ("$id",r.Id),("$key",Wall(key)),("$days",days))>0;
                    changed |= Exec("INSERT OR IGNORE INTO lead_alerts(reminder_id,occurrence,days,available_at) VALUES($id,$key,$days,$at)",tx,
                        ("$id",r.Id),("$key",Wall(key)),("$days",days),("$at",Utc(at)))>0;
                    break;
                }
            }
        }
        changed |= Exec("""
            DELETE FROM lead_alerts WHERE NOT EXISTS
            (SELECT 1 FROM reminders r WHERE r.id=lead_alerts.reminder_id AND
            ((r.scheduled=1 AND r.due=lead_alerts.occurrence) OR EXISTS
             (SELECT 1 FROM pending p WHERE p.reminder_id=r.id AND (p.moved=1 OR r.after_completion=1) AND p.scheduled_wall=lead_alerts.occurrence AND p.available_at>$now)))
            """,tx,("$now",Utc(now)))>0;
        return changed;
    }

    public List<(long Id,string Title)> NoteChoices()
    {
        lock(gate)
        {
            using var c=Command("SELECT id,title FROM notes WHERE deleted=0 ORDER BY title,id");
            using var rows=c.ExecuteReader();var result=new List<(long,string)>();
            while(rows.Read())result.Add((rows.GetInt64(0),rows.GetString(1)));
            return result;
        }
    }

    public string AgendaText()
    {
        var text=new StringBuilder("Relios Reminder · Kişisel ajanda\r\n");
        lock(gate)
        {
            using var tx=db.BeginTransaction(deferred:true);
            var pending=ReadPending("",tx).ToLookup(x=>x.ReminderId);
            foreach(var p in ReadPauses(tx))text.AppendLine($"{p.Category} · dönüş {p.Resume:dd.MM.yyyy}");
            foreach(var r in ReadReminders("WHERE deleted=0",tx).OrderBy(x=>x.Due))
            {
                text.AppendLine().AppendLine(r.Title).AppendLine($"{r.Category} · {r.Priority} · {r.State switch {ReminderState.Active=>"Etkin",ReminderState.Paused=>"Duraklatıldı",_=>"Tamamlandı"}}");
                if(r.Scheduled)text.AppendLine("Sıradaki: "+r.Due.ToString(r.DayOnly&&!r.DayAlert?"dd.MM.yyyy":"dd.MM.yyyy HH:mm"));
                text.AppendLine("Tekrar: "+Schedule.RepeatLabel(r)+(r.AfterCompletion?" · tamamlamadan itibaren":""));
                if(r.Repeat==RepeatKind.SelectedWeekdays)text.AppendLine("Günler: "+string.Join(", ",Enum.GetValues<DayOfWeek>().Where(d=>(r.WeekMask&Schedule.WeekBit(d))!=0).Select(d=>CultureInfo.GetCultureInfo("tr-TR").DateTimeFormat.GetDayName(d))));
                if(r.Repeat==RepeatKind.MonthlyNthWeekday)text.AppendLine($"Ayın {(r.Anchor.Day-1)/7+1}. {r.Anchor.ToString("dddd",CultureInfo.GetCultureInfo("tr-TR"))}");
                if(r.EndDate is {} end)text.AppendLine($"Son gün: {end:dd.MM.yyyy}");
                if(r.Exceptions.Length>0)text.AppendLine("Atlanan günler: "+r.Exceptions);
                if(r.LeadDays.Length>0)text.AppendLine("Ön uyarılar (gün önce): "+r.LeadDays);
                if(r.LinkedNote is {} note && Scalar("SELECT title FROM notes WHERE id=$id AND deleted=0",tx,("$id",note)) is string title)text.AppendLine("Bağlı not: "+title);
                foreach(var p in pending[r.Id])text.AppendLine($"{(p.Moved?"Taşındı":p.Snoozed?"Ertelendi":"Bekliyor")}: {p.ScheduledWall:dd.MM.yyyy HH:mm} → {p.AvailableAt.ToLocalTime():dd.MM.yyyy HH:mm}");
                if(r.Notes.Length>0)text.AppendLine(r.Notes);
            }
            tx.Commit();
        }
        return text.ToString();
    }
}
