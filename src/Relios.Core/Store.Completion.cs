using Microsoft.Data.Sqlite;

namespace Relios.Core;

public sealed partial class Store
{
    private sealed record LeadState(long Id,string Occurrence,int Days,string At,bool Dismissed,string? Shown);
    private List<LeadState> OccurrenceLeads(long id,DateTime occurrence,SqliteTransaction tx)
    {
        using var cmd=Command("SELECT id,occurrence,days,available_at,dismissed,shown_at FROM lead_alerts WHERE reminder_id=$id AND occurrence=$wall ORDER BY id",tx,("$id",id),("$wall",Wall(occurrence)));
        using var rows=cmd.ExecuteReader();var list=new List<LeadState>();
        while(rows.Read())list.Add(new(rows.GetInt64(0),rows.GetString(1),rows.GetInt32(2),rows.GetString(3),rows.GetBoolean(4),rows.IsDBNull(5)?null:rows.GetString(5)));
        return list;
    }
    private sealed record Completion(Reminder Before,Reminder After,List<PendingAlarm> Remaining,PendingAlarm? Removed,List<LeadState> RemovedLeads,long? CreatedPending);
    private Completion? lastCompletion;
    public bool HasCompletionUndo { get { lock(gate)return lastCompletion!=null; } }
    public void ForgetCompletion(){lock(gate)lastCompletion=null;}
    private Completion Capture(Reminder before,PendingAlarm? removed,SqliteTransaction tx,List<LeadState> previousLeads,long? createdPending)
    {
        var after=ReadReminders("WHERE id=$id",tx,("$id",before.Id)).Single();
        return new(before,after,ReadPending("WHERE p.reminder_id=$id",tx,("$id",before.Id)),removed,previousLeads,createdPending);
    }

    public void UndoCompletion()
    {
        lock(gate)
        {
            var undo=lastCompletion??throw new InvalidOperationException("Geri alınacak tamamlama yok.");
            using var tx=db.BeginTransaction();
            long id=undo.After.Id;
            if(ReadReminders("WHERE id=$id",tx,("$id",id)).SingleOrDefault()!=undo.After ||
               !ReadPending("WHERE p.reminder_id=$id",tx,("$id",id)).SequenceEqual(undo.Remaining))
                throw new InvalidOperationException("Bu alarm sonradan değişti. Geri alınamadı.");
            if(undo.CreatedPending is long created)
            {
                Exec("DELETE FROM lead_alerts WHERE reminder_id=$id AND occurrence=(SELECT scheduled_wall FROM pending WHERE id=$p)",tx,("$id",id),("$p",created));
                Exec("DELETE FROM pending WHERE id=$p",tx,("$p",created));
            }
            Write(undo.Before,tx);
            if(undo.Removed is {} p)
                Exec("INSERT INTO pending(id,reminder_id,scheduled_wall,available_at,snoozed,moved) VALUES($p,$id,$wall,$at,$s,$m)",tx,
                    ("$p",p.Id),("$id",id),("$wall",Wall(p.ScheduledWall)),("$at",Utc(p.AvailableAt)),("$s",p.Snoozed),("$m",p.Moved));
            // Only a schedule advance caused by this completion can orphan its next cycle's warnings.
            if(undo.After.Scheduled && (!undo.Before.Scheduled || undo.Before.Due!=undo.After.Due))
                Exec("""
                    DELETE FROM lead_alerts WHERE reminder_id=$id AND occurrence=$wall
                    AND NOT EXISTS (SELECT 1 FROM pending WHERE reminder_id=$id AND scheduled_wall=$wall AND moved=1)
                    """,tx,("$id",id),("$wall",Wall(undo.After.Due)));
            foreach(var lead in undo.RemovedLeads)
                Exec("INSERT OR IGNORE INTO lead_alerts(id,reminder_id,occurrence,days,available_at,dismissed,shown_at) VALUES($key,$id,$occ,$days,$at,$dismissed,$shown)",tx,
                    ("$key",lead.Id),("$id",id),("$occ",lead.Occurrence),("$days",lead.Days),("$at",lead.At),("$dismissed",lead.Dismissed),("$shown",lead.Shown));
            HistoryAdd(undo.Before.Title,"Tamamlama geri alındı",DateTimeOffset.UtcNow,tx);
            tx.Commit();lastCompletion=null;
        }
    }
}
