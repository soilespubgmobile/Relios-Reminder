using Relios.Core;
using Microsoft.Data.Sqlite;

// Fixture connections must release their file handles on disposal, including on Windows.
SqliteConnection FixtureConnection(string path)=>new(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());

var utc=TimeZoneInfo.Utc;
var t=new DateTime(2026,12,7,9,0,0);
DateTimeOffset U(DateTime x)=>Schedule.ToUtc(x,utc);
Reminder R(DateTime d,RepeatKind kind=RepeatKind.Once,int interval=1)=>new(){Title="Türkçe hatırlatma",Anchor=d,Due=d,Repeat=kind,Interval=interval};
int count=0,failed=0;
void Check(string name,Action test){count++;try{test();Console.WriteLine("PASS  "+name);}catch(Exception ex){failed++;Console.WriteLine("FAIL  "+name+": "+ex);}}
void Eq<T>(T expected,T actual){if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new Exception($"Expected {expected}, got {actual}");}
void Throws<T>(Action a) where T:Exception{try{a();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
var temp=Path.Combine(Path.GetTempPath(),"Relios-tests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
void Db(Action<Store,string> a){string file=Path.Combine(temp,Guid.NewGuid()+".db");using var s=new Store(file);a(s,file);}
DateTime? Next(Reminder r,DateTime d)=>Schedule.NextAfter(r,U(d),utc);
Check("Once has no next occurrence",()=>Eq<DateTime?>(null,Next(R(t),t)));
Check("Daily keeps original time",()=>Eq<DateTime?>(t.AddDays(1),Next(R(t,RepeatKind.Daily),t.AddHours(6))));
Check("Every 3 minutes",()=>Eq<DateTime?>(t.AddMinutes(9),Next(R(t,RepeatKind.Minutes,3),t.AddMinutes(7))));
Check("Hourly gap coalescing",()=>Eq<DateTime?>(t.AddHours(12),Next(R(t,RepeatKind.Hours,3),t.AddHours(10))));
Check("Weekly interval",()=>Eq<DateTime?>(t.AddDays(14),Next(R(t,RepeatKind.Weekly,2),t)));
Check("Month 31 clamps then recovers",()=>{var a=new DateTime(2027,1,31,9,0,0);var r=R(a,RepeatKind.Monthly);var feb=a.AddMonths(1);Eq<DateTime?>(feb,Next(r,a));Eq<DateTime?>(a.AddMonths(2),Next(r with{Due=feb},feb));});
Check("Leap day clamps then recovers",()=>{var a=new DateTime(2024,2,29,9,0,0);var r=R(a,RepeatKind.Yearly);Eq<DateTime?>(new DateTime(2025,2,28,9,0,0),Next(r,a));Eq<DateTime?>(a.AddYears(4),Next(r,a.AddYears(3)));});
Check("Last day of month",()=>{var a=new DateTime(2027,1,31,9,0,0);Eq<DateTime?>(new DateTime(2027,2,28,9,0,0),Next(R(a,RepeatKind.MonthEnd),a));});
Check("Fifth weekday skips absent month",()=>{var a=new DateTime(2027,3,29,9,0,0);Eq<DateTime?>(new DateTime(2027,5,31,9,0,0),Next(R(a,RepeatKind.MonthlyNthWeekday),a));});
Check("Weekdays skips weekend",()=>{var f=t.AddDays(4);Eq<DateTime?>(t.AddDays(7),Next(R(f,RepeatKind.Weekdays),f));});
Check("Selected weekdays",()=>Eq<DateTime?>(t.AddDays(2),Next(R(t,RepeatKind.SelectedWeekdays) with{WeekMask=Schedule.WeekBit(DayOfWeek.Monday)|Schedule.WeekBit(DayOfWeek.Wednesday)},t)));
Check("End date inclusive",()=>{var r=R(t,RepeatKind.Daily) with{EndDate=t.AddDays(1).Date};Eq<DateTime?>(t.AddDays(1),Next(r,t));Eq<DateTime?>(null,Next(r,t.AddDays(1)));});
Check("Decades of missed minutes",()=>{var a=new DateTime(1990,1,1);Eq<DateTime?>(t.AddMinutes(1),Next(R(a,RepeatKind.Minutes),t));});
Check("Reject invalid title and interval",()=>{Throws<ArgumentException>(()=>Schedule.Validate(R(t) with{Title=" "}));Throws<ArgumentException>(()=>Schedule.Validate(R(t) with{Interval=0}));});
Check("Reject invalid weekday or month end",()=>{Throws<ArgumentException>(()=>Schedule.Validate(R(t,RepeatKind.Weekdays) with{Anchor=t.AddDays(5),Due=t.AddDays(5)}));Throws<ArgumentException>(()=>Schedule.Validate(R(t,RepeatKind.MonthEnd)));});
var ny=TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows()?"Eastern Standard Time":"America/New_York");
Check("DST nonexistent hour moves to valid time",()=>Eq(new DateTimeOffset(2027,3,14,7,0,0,TimeSpan.Zero),Schedule.ToUtc(new DateTime(2027,3,14,2,30,0),ny)));
Check("DST repeated hour uses first occurrence",()=>Eq(new DateTimeOffset(2027,11,7,5,30,0,TimeSpan.Zero),Schedule.ToUtc(new DateTime(2027,11,7,1,30,0),ny)));
Check("One-time alarm persists and completes",()=>Db((s,f)=>{var id=s.Save(R(t));Eq(false,s.GenerateDue(U(t.AddSeconds(-1)),utc));Eq(true,s.GenerateDue(U(t),utc));Eq(1,s.Ready(U(t)).Count);Eq(false,s.GenerateDue(U(t),utc));using(var reopened=new Store(f)){var p=reopened.Ready(U(t)).Single();reopened.Act(p.Id,AlarmAction.Complete,U(t));}Eq(ReminderState.Completed,s.Get(id)!.State);Eq(0,s.Ready(U(t.AddDays(2))).Count);}));
Check("Snooze does not move normal occurrence",()=>Db((s,_)=>{var id=s.Save(R(t,RepeatKind.Daily));s.GenerateDue(U(t),utc);var p=s.Ready(U(t)).Single();s.Act(p.Id,AlarmAction.Snooze,U(t),U(t.AddDays(2)));Eq(t.AddDays(1),s.Get(id)!.Due);s.GenerateDue(U(t.AddDays(1)),utc);Eq(1,s.Ready(U(t.AddDays(1))).Count);Eq(2,s.Snapshot().Pending.Count);s.Act(s.Ready(U(t.AddDays(1))).Single().Id,AlarmAction.Complete,U(t.AddDays(1)));s.GenerateDue(U(t.AddDays(2)),utc);Eq(2,s.Ready(U(t.AddDays(2))).Count);}));
Check("Clock reversal does not replay completed alarm",()=>Db((s,_)=>{s.Save(R(t,RepeatKind.Daily));s.GenerateDue(U(t),utc);s.Act(s.Ready(U(t)).Single().Id,AlarmAction.Complete,U(t));s.GenerateDue(U(t.AddHours(-1)),utc);s.GenerateDue(U(t),utc);Eq(0,s.Ready(U(t)).Count);}));
Check("Missed alarms coalesce",()=>Db((s,_)=>{var id=s.Save(R(t,RepeatKind.Minutes));s.GenerateDue(U(t.AddDays(30)),utc);Eq(1,s.Ready(U(t.AddDays(30))).Count);Eq(t.AddDays(30).AddMinutes(1),s.Get(id)!.Due);s.GenerateDue(U(t.AddDays(30).AddMinutes(1)),utc);Eq(1,s.Ready(U(t.AddDays(30).AddMinutes(1))).Count);}));
Check("Pause, restore, trash and permanent deletion",()=>Db((s,_)=>{var id=s.Save(R(t));s.GenerateDue(U(t),utc);s.ChangeState(id,ReminderState.Paused);Eq(0,s.Ready(U(t)).Count);s.ChangeState(id,ReminderState.Active);Eq(1,s.Ready(U(t)).Count);s.ChangeState(id,ReminderState.Active,true);Eq(0,s.Ready(U(t)).Count);s.ChangeState(id,ReminderState.Active,false);Eq(1,s.Ready(U(t)).Count);s.ChangeState(id,ReminderState.Active,true);s.Purge(id);Eq<Reminder?>(null,s.Get(id));Eq(0,s.Snapshot().Pending.Count);}));
Check("Stale editor cannot undo schedule advancement",()=>Db((s,_)=>{var id=s.Save(R(t,RepeatKind.Daily));var old=s.Get(id)!;s.GenerateDue(U(t),utc);Throws<InvalidOperationException>(()=>s.Save(old with{Title="changed"},expected:old));Eq(t.AddDays(1),s.Get(id)!.Due);}));
Check("Duplicate import and invalid import rollback",()=>Db((s,_)=>{s.Save(R(t));var json=s.ExportJson();Eq(0,s.ImportJson(json));using var other=new Store(Path.Combine(temp,Guid.NewGuid()+".db"));Eq(1,other.ImportJson(json));Eq(ReminderState.Paused,other.Load().Single().State);Eq(0,other.ImportJson(json));Throws<ArgumentException>(()=>other.ImportJson("{\"Format\":99,\"Reminders\":[]}"));}));
Check("Full backup contains pending and settings",()=>Db((s,_)=>{s.Save(R(t));s.SetSetting("theme","Midnight");s.GenerateDue(U(t),utc);var copy=Path.Combine(temp,Guid.NewGuid()+".db");s.Backup(copy);using var backup=new Store(copy);Eq("ok",backup.CheckIntegrity());Eq(1,backup.Ready(U(t)).Count);Eq("Midnight",backup.Setting("theme",""));Throws<IOException>(()=>s.Backup(copy));}));
Check("100 simultaneous alarms and no duplicates",()=>Db((s,_)=>{for(int i=0;i<100;i++)s.Save(R(t) with{Title="Task "+i});s.GenerateDue(U(t),utc);Eq(100,s.Ready(U(t)).Count);s.GenerateDue(U(t),utc);Eq(100,s.Ready(U(t)).Count);}));
Check("10000 future tasks",()=>Db((s,_)=>{for(int i=0;i<10000;i++)s.Save(R(t.AddDays(2)) with{Title="Task "+i});Eq(10000,s.Load().Count);Eq(false,s.GenerateDue(U(t),utc));Eq("ok",s.CheckIntegrity());}));
Check("Future database version refused",()=>{var f=Path.Combine(temp,Guid.NewGuid()+".db");using(var c=FixtureConnection(f)){c.Open();using var cmd=c.CreateCommand();cmd.CommandText="PRAGMA user_version=99";cmd.ExecuteNonQuery();}Throws<InvalidOperationException>(()=>{using var s=new Store(f);});});

Check("Excluded dates are canonical and validated",()=>{
    var value=Schedule.FormatExceptions(new[]{t.AddDays(2),t.AddDays(1),t.AddDays(1)});
    Eq("2026-12-08;2026-12-09",value);
    Throws<ArgumentException>(()=>Schedule.ParseExceptions("2026-02-30"));
    Throws<ArgumentException>(()=>Schedule.Validate(R(t) with{Exceptions="2026-12-07"}));
    Throws<ArgumentException>(()=>Schedule.Validate(R(t) with{Exceptions="2026-12-09;2026-12-08"}));
});
Check("Preview follows the same excluded-day schedule",()=>{
    var r=R(t,RepeatKind.Daily) with{Exceptions="2026-12-08;2026-12-10",EndDate=t.AddDays(4)};
    Eq("2026-12-07,2026-12-09,2026-12-11",string.Join(',',Schedule.Preview(r,utc).Select(x=>x.ToString("yyyy-MM-dd"))));
});
Check("Dense minute schedule skips whole excluded days",()=>{
    var r=R(t,RepeatKind.Minutes,3) with{Exceptions="2026-12-07;2026-12-08"};
    Eq<DateTime?>(new DateTime(2026,12,9),Schedule.FirstEligible(r,utc));
});
Check("Excluded one-time or end date yields no occurrence",()=>{
    Eq<DateTime?>(null,Schedule.FirstEligible(R(t) with{Exceptions="2026-12-07"},utc));
    Eq<DateTime?>(null,Schedule.NextAfter(R(t,RepeatKind.Daily) with{EndDate=t.AddDays(1),Exceptions="2026-12-08"},U(t),utc));
});
Check("Excluded dates persist and do not produce alarms",()=>Db((s,f)=>{
    var id=s.Save(R(t,RepeatKind.Daily) with{Exceptions="2026-12-08"});
    s.GenerateDue(U(t),utc);s.Act(s.Ready(U(t)).Single().Id,AlarmAction.Complete,U(t));
    Eq(false,s.GenerateDue(U(t.AddDays(1)),utc));Eq(t.AddDays(2),s.Get(id)!.Due);
    using var reopened=new Store(f);Eq("2026-12-08",reopened.Get(id)!.Exceptions);
}));
Check("Visible-delivery audit is idempotent across reopen and snooze",()=>Db((s,f)=>{
    s.Save(R(t));s.GenerateDue(U(t),utc);var alarms=s.Ready(U(t));
    Eq(1,s.RecordShown(alarms,U(t)));Eq(0,s.RecordShown(alarms,U(t)));
    using(var other=new Store(f))Eq(0,other.RecordShown(alarms,U(t)));
    s.Act(alarms.Single().Id,AlarmAction.Snooze,U(t),U(t.AddMinutes(5)));
    Eq(0,s.RecordShown(alarms,U(t.AddMinutes(6))));
    var snoozed=s.Ready(U(t.AddMinutes(5)));Eq(1,s.RecordShown(snoozed,U(t.AddMinutes(5))));
    Eq(2,s.History().Count(h=>h.Action=="Alarm penceresinde gösterildi"));
}));
Check("Stale visible delivery cannot audit a rescheduled alarm",()=>Db((s,_)=>{
    var id=s.Save(R(t));s.GenerateDue(U(t),utc);var old=s.Get(id)!;var alarms=s.Ready(U(t));
    s.Save(old with{Anchor=t.AddDays(1),Due=t.AddDays(1),Scheduled=true},expected:old,resetPending:true);
    Eq(0,s.RecordShown(alarms,U(t)));Eq(0,s.Snapshot().Pending.Count);
}));
Check("Finish handles queued and future occurrences transactionally",()=>Db((s,_)=>{
    var id=s.Save(R(t,RepeatKind.Daily));s.GenerateDue(U(t),utc);s.Finish(id,false,U(t),utc);
    Eq(0,s.Ready(U(t)).Count);Eq(t.AddDays(1),s.Get(id)!.Due);
    s.Finish(id,true,U(t),utc);Eq(t.AddDays(2),s.Get(id)!.Due);
}));
Check("State undo succeeds only for an unchanged reminder",()=>Db((s,_)=>{
    var id=s.Save(R(t,RepeatKind.Daily));var pair=s.ChangeState(id,ReminderState.Active,true);
    s.UndoState(pair.Before,pair.After);Eq(false,s.Get(id)!.Deleted);
    pair=s.ChangeState(id,ReminderState.Paused);s.SetPinned(id,true);
    Throws<InvalidOperationException>(()=>s.UndoState(pair.Before,pair.After));Eq(ReminderState.Paused,s.Get(id)!.State);
}));
Check("Trash preserves latest completion and stale expected state is refused",()=>Db((s,_)=>{
    var id=s.Save(R(t));var old=s.Get(id)!;s.Finish(id,false,U(t),utc);
    Throws<InvalidOperationException>(()=>s.ChangeState(id,ReminderState.Active,true,old));
    var pair=s.ChangeState(id,ReminderState.Active,true);Eq(ReminderState.Completed,pair.After.State);
    s.UndoState(pair.Before,pair.After);Eq(ReminderState.Completed,s.Get(id)!.State);
}));
Check("Settings validation is atomic and reset preserves data",()=>Db((s,_)=>{
    s.Save(R(t));s.GenerateDue(U(t),utc);s.SetSetting("theme","Midnight");
    Throws<ArgumentException>(()=>s.SetSettings(new Dictionary<string,string>{{"theme","Warm Paper"},{"volume","101"}}));
    Eq("Midnight",s.Setting("theme",""));
    s.ResetPreferences();Eq("Graphite",s.Setting("theme",""));Eq(1,s.Load().Count);Eq(1,s.Snapshot().Pending.Count);
}));
Check("Invalid settings stored by an old version use safe defaults",()=>Db((s,f)=>{
    using var connection=FixtureConnection(f);connection.Open();using var cmd=connection.CreateCommand();
    cmd.CommandText="INSERT INTO settings(key,value) VALUES('volume','broken'),('quiet_start','99:00'),('theme','unknown');";cmd.ExecuteNonQuery();
    Eq("40",s.Setting("volume","40"));Eq("22:00",s.Setting("quiet_start","22:00"));Eq("Graphite",s.Setting("theme","Graphite"));
}));
Check("Daily backup retention keeps its thirty managed backups",()=>Db((s,f)=>{
    var folder=Path.Combine(Path.GetDirectoryName(f)!,"Backups");Directory.CreateDirectory(folder);
    for(int i=1;i<=35;i++)File.WriteAllText(Path.Combine(folder,"Relios-Daily-"+t.AddDays(-i).ToString("yyyyMMdd")+".db"),"older backup");
    var unrelated=Path.Combine(folder,"personal.txt");File.WriteAllText(unrelated,"untouched");
    var invalid=Path.Combine(folder,"Relios-Daily-20261340.db");File.WriteAllText(invalid,"untouched");
    s.DailyBackup(t.Date);
    Eq(30,Directory.EnumerateFiles(folder,"Relios-Daily-*.db").Count(p=>p!=invalid));
    Eq("untouched",File.ReadAllText(unrelated));Eq("untouched",File.ReadAllText(invalid));
    using var backup=new Store(Directory.EnumerateFiles(folder,"Relios-Daily-*-"+t.ToString("yyyyMMdd")+".db").Single());Eq("ok",backup.CheckIntegrity());
}));
Check("Diagnostic report does not expose contents or paths",()=>Db((s,f)=>{
    s.Save(R(t) with{Title="SECRET_TITLE",Notes="SECRET_CONTENT"});s.GenerateDue(U(t),utc);
    var report=s.DiagnosticReport();Eq(false,report.Contains("SECRET_"));Eq(false,report.Contains(f));Eq(true,report.Contains("Bütünlük: ok"));
}));
Check("Concurrent workers produce one durable occurrence",()=>Db((s,f)=>{
    s.Save(R(t,RepeatKind.Daily));using var second=new Store(f);
    Parallel.Invoke(()=>s.GenerateDue(U(t),utc),()=>second.GenerateDue(U(t),utc));
    Eq(1,s.Ready(U(t)).Count);Eq(t.AddDays(1),s.Load().Single().Due);
}));
Check("Daily wall-clock recurrence stays at local time across DST",()=>{
    var start=new DateTime(2027,3,13,9,0,0);var r=R(start,RepeatKind.Daily);
    var next=Schedule.NextAfter(r,Schedule.ToUtc(start,ny),ny)!.Value;
    Eq(start.AddDays(1),next);Eq(TimeSpan.FromHours(23),Schedule.ToUtc(next,ny)-Schedule.ToUtc(start,ny));
});
Check("History retention is bounded",()=>Db((s,f)=>{
    using(var connection=FixtureConnection(f)){
        connection.Open();using var cmd=connection.CreateCommand();
        cmd.CommandText="WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<5100) INSERT INTO history(title,action,at) SELECT 'test','test','2026-12-07T09:00:00.0000000Z' FROM n;";cmd.ExecuteNonQuery();
    }
    s.Save(R(t),"Created");
    using var c=FixtureConnection(f);c.Open();using var countCmd=c.CreateCommand();countCmd.CommandText="SELECT COUNT(*) FROM history";
    Eq(5000,Convert.ToInt32(countCmd.ExecuteScalar()));Eq(1000,s.History().Count);
}));

string LegacyDatabase(int version)
{
    var folder=Path.Combine(temp,"legacy-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
    var path=Path.Combine(folder,"reminders.db");
    using var connection=FixtureConnection(path);connection.Open();using var command=connection.CreateCommand();
    command.CommandText="""
        CREATE TABLE reminders(id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT NOT NULL,notes TEXT NOT NULL,category TEXT NOT NULL,priority TEXT NOT NULL,
            anchor TEXT NOT NULL,due TEXT NOT NULL,snooze TEXT,repeat INTEGER NOT NULL,interval INTEGER NOT NULL CHECK(interval BETWEEN 1 AND 365),sound INTEGER NOT NULL,state INTEGER NOT NULL,deleted INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE history(id INTEGER PRIMARY KEY,title TEXT NOT NULL,action TEXT NOT NULL,at TEXT NOT NULL);
        CREATE TABLE settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
        INSERT INTO reminders VALUES(1,'Legacy title','Legacy notes','Kişisel','Normal','2026-12-07T09:00:00','2026-12-07T09:00:00','2026-12-07T09:15:00.0000000Z',3,1,1,0,0);
        INSERT INTO history VALUES(1,'Legacy title','Created','2026-12-06T09:00:00.0000000Z');
        INSERT INTO settings VALUES('theme','Midnight');
        PRAGMA user_version=1;
        """;
    command.ExecuteNonQuery();
    if(version>=2)
    {
        command.CommandText="""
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
            """;
        command.ExecuteNonQuery();
    }
    if(version>=3)
    {
        command.CommandText="""
            ALTER TABLE reminders ADD COLUMN exceptions TEXT NOT NULL DEFAULT '';
            ALTER TABLE pending ADD COLUMN shown_at TEXT;
            CREATE TABLE notes(id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT NOT NULL,content TEXT NOT NULL,search_text TEXT NOT NULL,created_at TEXT NOT NULL,updated_at TEXT NOT NULL,revision INTEGER NOT NULL DEFAULT 1 CHECK(revision>=1),pinned INTEGER NOT NULL DEFAULT 0,archived INTEGER NOT NULL DEFAULT 0,deleted INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX notes_view ON notes(deleted,archived,pinned,updated_at);
            INSERT INTO notes(title,content,search_text,created_at,updated_at) VALUES('Eski not','Çığ','ÇIĞ','2026-12-07T09:00:00.0000000Z','2026-12-07T09:00:00.0000000Z');
            PRAGMA user_version=3;
            """;
        command.ExecuteNonQuery();
    }
    if(version==4)
    {
        command.CommandText="""
            ALTER TABLE reminders ADD COLUMN after_completion INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE reminders ADD COLUMN day_only INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE reminders ADD COLUMN day_alert INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE reminders ADD COLUMN lead_days TEXT NOT NULL DEFAULT '';
            ALTER TABLE reminders ADD COLUMN linked_note INTEGER REFERENCES notes(id) ON DELETE SET NULL;
            ALTER TABLE pending ADD COLUMN moved INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE lead_alerts(id INTEGER PRIMARY KEY AUTOINCREMENT,reminder_id INTEGER NOT NULL REFERENCES reminders(id) ON DELETE CASCADE,occurrence TEXT NOT NULL,days INTEGER NOT NULL,available_at TEXT NOT NULL,dismissed INTEGER NOT NULL DEFAULT 0,shown_at TEXT,UNIQUE(reminder_id,occurrence,days));
            CREATE TABLE category_pauses(category TEXT PRIMARY KEY,start_day TEXT NOT NULL,resume_day TEXT NOT NULL);
            UPDATE reminders SET linked_note=1,lead_days='1,7';
            UPDATE pending SET moved=1,shown_at='2026-12-07T09:16:00.0000000Z';
            INSERT INTO category_pauses VALUES('Kişisel','2026-12-07T00:00:00','2026-12-10T00:00:00');
            INSERT INTO lead_alerts(reminder_id,occurrence,days,available_at,dismissed) VALUES(1,'2026-12-08T09:00:00',1,'2026-12-07T09:00:00.0000000Z',1);
            PRAGMA user_version=4;
            """;
        command.ExecuteNonQuery();
    }
    return path;
}
Check("V1 upgrade preserves data, snooze and original-schema backup",()=>{
    var path=LegacyDatabase(1);
    using var store=new Store(path);
    Eq("Legacy notes",store.Get(1)!.Notes);Eq("Midnight",store.Setting("theme",""));Eq(1,store.History().Count);
    store.GenerateDue(U(t),utc);Eq(0,store.Ready(U(t)).Count);Eq(1,store.Ready(U(t.AddMinutes(15))).Count);
    Eq(t.AddDays(1),store.Get(1)!.Due);Eq("ok",store.CheckIntegrity());
    var backup=Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(path)!,"Backups"),"Before-v2-*.db").Single();
    using var c=FixtureConnection(backup);c.Open();using var cmd=c.CreateCommand();cmd.CommandText="PRAGMA user_version";Eq(1,Convert.ToInt32(cmd.ExecuteScalar()));
});
Check("V2 upgrade preserves pending identity and permits delivery audit",()=>{
    var path=LegacyDatabase(2);
    using var store=new Store(path);
    var alarms=store.Ready(U(t.AddMinutes(15)));Eq(42L,alarms.Single().Id);Eq(true,alarms.Single().Snoozed);
    Eq(1,store.RecordShown(alarms,U(t.AddMinutes(15))));Eq("",store.Get(1)!.Exceptions);Eq("ok",store.CheckIntegrity());
    var backup=Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(path)!,"Backups"),"Before-v3-*.db").Single();
    using var c=FixtureConnection(backup);c.Open();using var cmd=c.CreateCommand();cmd.CommandText="PRAGMA user_version";Eq(2,Convert.ToInt32(cmd.ExecuteScalar()));
});
Check("Rejected future schema does not change the original database bytes",()=>{
    var path=Path.Combine(temp,Guid.NewGuid()+".db");
    using(var c=FixtureConnection(path)){c.Open();using var cmd=c.CreateCommand();cmd.CommandText="PRAGMA user_version=99;";cmd.ExecuteNonQuery();}
    var before=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
    Throws<InvalidOperationException>(()=>{using var store=new Store(path);});
    Eq(Convert.ToHexString(before),Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))));
});

Check("0.5 schema upgrade preserves dates, snooze identity, notes, preferences and history",()=>{
    var path=LegacyDatabase(3);
    using var s=new Store(path);
    Eq(t.AddDays(1),s.Get(1)!.Due);Eq(t,s.Get(1)!.Anchor);Eq(false,s.Get(1)!.AfterCompletion);
    Eq(42L,s.Ready(U(t.AddMinutes(15))).Single().Id);Eq(U(t.AddMinutes(15)),s.Snapshot().Pending.Single().AvailableAt);
    Eq("Çığ",s.GetNote(1)!.Content);Eq("Midnight",s.Setting("theme",""));Eq(1,s.History().Count);
    var before=Directory.GetFiles(Path.Combine(Path.GetDirectoryName(path)!,"Backups"),"Before-v4-*.db").Single();
    using var staged=Recovery.Prepare(before,path,U(t),utc);Eq(3,staged.Preview.SourceSchemaVersion);
});
Check("Completion-based cycle waits; late completion and undo survive scheduler scans",()=>Db((s,f)=>{
    var id=s.Save(R(t,RepeatKind.Daily,90) with{AfterCompletion=true});
    s.GenerateDue(U(t.AddDays(12)),utc);Eq(false,s.Get(id)!.Scheduled);
    var p=s.Ready(U(t.AddDays(12))).Single();s.Act(p.Id,AlarmAction.Complete,U(t.AddDays(12)),zone:utc);
    Eq(t.AddDays(102),s.Get(id)!.Due);s.GenerateDue(U(t.AddDays(13)),utc);s.UndoCompletion();
    Eq(false,s.Get(id)!.Scheduled);Eq(p,s.Ready(U(t.AddDays(13))).Single());
    using var reopened=new Store(f);Eq(p,reopened.Ready(U(t.AddDays(13))).Single());
}));
Check("Completion undo refuses a stale edit",()=>Db((s,_)=>{
    var id=s.Save(R(t,RepeatKind.Daily));s.Finish(id,false,U(t),utc);
    s.Save(s.Get(id)! with{Title="Yeni başlık"});Throws<InvalidOperationException>(s.UndoCompletion);Eq("Yeni başlık",s.Get(id)!.Title);
}));
Check("Moved occurrence works across the following repeat and is not delivered twice",()=>Db((s,_)=>{
    var id=s.Save(R(t,RepeatKind.Weekly));s.MoveOccurrence(s.Get(id)!,t.AddDays(9),U(t.AddDays(-3)),utc);
    s.GenerateDue(U(t),utc);Eq(0,s.Ready(U(t)).Count);
    s.GenerateDue(U(t.AddDays(7)),utc);var ordinary=s.Ready(U(t.AddDays(7))).Single();Eq(false,ordinary.Moved);
    s.Act(ordinary.Id,AlarmAction.Complete,U(t.AddDays(7)),zone:utc);
    var moved=s.Ready(U(t.AddDays(9))).Single();Eq(true,moved.Moved);Eq(t,moved.ScheduledWall);
    s.Act(moved.Id,AlarmAction.Complete,U(t.AddDays(9)),zone:utc);Eq(t.AddDays(14),s.Get(id)!.Due);
}));
Check("Multiple advance warnings close independently and a completed job cancels remaining warnings",()=>Db((s,f)=>{
    var id=s.Save(R(t) with{LeadDays="1,7,30"});
    foreach(var day in new[]{30,7})
    {
        var at=U(t.AddDays(-day));s.GenerateDue(at,utc);
        var alert=s.Ready(at).Single();Eq(day,alert.LeadDays);s.Act(alert.Id,AlarmAction.Complete,at);
        using var reopen=new Store(f);reopen.GenerateDue(at,utc);Eq(0,reopen.Ready(at).Count);
    }
    s.Finish(id,false,U(t.AddDays(-5)),utc);s.GenerateDue(U(t.AddDays(-1)),utc);Eq(0,s.Ready(U(t)).Count);
    s.UndoCompletion();s.GenerateDue(U(t.AddDays(-1)),utc);Eq(1,s.Ready(U(t.AddDays(-1))).Single().LeadDays);
}));
Check("Date-only tasks stay visible without an alarm; opted-in evening fires once",()=>Db((s,_)=>{
    var a=s.Save(R(t.Date) with{DayOnly=true});var b=s.Save(R(t.Date.AddHours(18)) with{DayOnly=true,DayAlert=true});
    s.GenerateDue(U(t),utc);Eq(0,s.Ready(U(t)).Count);Eq(a,s.Snapshot().Pending.Single().ReminderId);
    s.GenerateDue(U(t.Date.AddHours(18)),utc);Eq(b,s.Ready(U(t.Date.AddHours(18))).Single().ReminderId);
    s.Finish(a,false,U(t),utc);Eq(ReminderState.Completed,s.Get(a)!.State);
}));
Check("Category pause survives restart; missed one-offs return and calendar repeats resume in phase",()=>Db((s,f)=>{
    var single=s.Save(R(t));var weekly=s.Save(R(t,RepeatKind.Weekly));var other=s.Save(R(t) with{Category="Ev"});
    s.PauseCategory("Kişisel",t.Date.AddDays(9),U(t.AddDays(-1)),utc);
    using var reopen=new Store(f);reopen.GenerateDue(U(t),utc);Eq(other,reopen.Ready(U(t)).Single().ReminderId);
    reopen.Act(reopen.Ready(U(t)).Single().Id,AlarmAction.Complete,U(t));
    reopen.GenerateDue(U(t.AddDays(9)),utc);Eq(single,reopen.Ready(U(t.AddDays(9))).Single().ReminderId);
    Eq(t.AddDays(14),reopen.Get(weekly)!.Due);Eq(0,reopen.CategoryPauses().Count);
}));
Check("Linked note updates, retirement and permanent deletion leave the reminder intact",()=>Db((s,_)=>{
    var n=s.SaveNote(new Note{Title="Servis",Content="Eski"});var id=s.Save(R(t) with{LinkedNote=n.Id});
    n=s.SaveNote(n with{Content="Yeni"});Eq("Yeni",s.GetNote(s.Get(id)!.LinkedNote!.Value)!.Content);
    n=s.SaveNote(n with{Deleted=true});s.DeleteNote(n);Eq<long?>(null,s.Get(id)!.LinkedNote);Eq(t,s.Get(id)!.Due);
}));
Check("Agenda describes recurrence, moved dates, lead times and linked note in Turkish",()=>Db((s,_)=>{
    var n=s.SaveNote(new Note{Title="Servis defteri"});var id=s.Save(R(t,RepeatKind.Weekly) with{LeadDays="1,7",LinkedNote=n.Id});
    s.MoveOccurrence(s.Get(id)!,t.AddDays(-1),U(t.AddDays(-2)),utc);
    var text=s.AgendaText();foreach(var token in new[]{"Türkçe hatırlatma","Her hafta","Taşındı","06.12.2026","07.12.2026","1,7","Servis defteri"})Eq(true,text.Contains(token));
}));
Check("Cold rescue preserves damaged files and restores all new features in another folder",()=>Db((s,_)=>{
    var folder=Path.Combine(temp,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
    var corrupt=Path.Combine(folder,"reminders.db");File.WriteAllText(corrupt,"bozuk dosya");File.WriteAllText(corrupt+"-wal","eski wal");
    var n=s.SaveNote(new Note{Title="Bağlı not"});var id=s.Save(R(t,RepeatKind.Weekly) with{DayOnly=true,DayAlert=true,AfterCompletion=true,LeadDays="1,7",LinkedNote=n.Id});
    s.MoveOccurrence(s.Get(id)!,t.AddDays(2),U(t.AddDays(-3)),utc);s.PauseCategory("Başka",t.AddDays(1),U(t),utc);
    var source=Path.Combine(folder,"tam.db");s.Backup(source);
    var target=Recovery.RescueTarget(folder);using var prepared=Recovery.Prepare(source,target,U(t),utc);Recovery.ActivateRescue(prepared);
    Eq(target,Recovery.ActiveDatabase(folder));Eq("bozuk dosya",File.ReadAllText(corrupt));Eq("eski wal",File.ReadAllText(corrupt+"-wal"));
    using var rec=new Store(target);var r=rec.Get(id)!;Eq(ReminderState.Paused,r.State);Eq(true,r.DayOnly&&r.DayAlert&&r.AfterCompletion);
    Eq("1,7",r.LeadDays);Eq(n.Title,rec.GetNote(r.LinkedNote!.Value)!.Title);Eq(true,rec.Snapshot().Pending.Single().Moved);
    Eq("Başka",rec.CategoryPauses().Single().Category);
}));
Check("Snoozed occurrence is delivered once across process-equivalent database reopen",()=>Db((s,f)=>{
    var id=s.Save(R(t));s.GenerateDue(U(t),utc);var p=s.Ready(U(t)).Single();
    s.Act(p.Id,AlarmAction.Snooze,U(t),U(t.AddMinutes(5)));
    using var reopened=new Store(f);reopened.GenerateDue(U(t.AddMinutes(4)),utc);Eq(0,reopened.Ready(U(t.AddMinutes(4))).Count);
    reopened.GenerateDue(U(t.AddMinutes(5)),utc);Eq(p.Id,reopened.Ready(U(t.AddMinutes(5))).Single().Id);
    reopened.Act(p.Id,AlarmAction.Complete,U(t.AddMinutes(5)));reopened.GenerateDue(U(t.AddHours(1)),utc);Eq(0,reopened.Ready(U(t.AddHours(1))).Count);
}));

Check("Deep portable data paths support database, full backup and startup rescue",()=>{
    string deep=Path.Combine(temp,new string('a',78),new string('b',78),new string('c',78));
    Directory.CreateDirectory(deep);
    string backup=Path.Combine(deep,"yedek.db");
    using(var store=new Store(Path.Combine(deep,"reminders.db"))){store.Save(R(t));store.Backup(backup);}
    var target=Recovery.RescueTarget(deep);
    using var preview=Recovery.Prepare(backup,target,U(t),utc);
    Recovery.ActivateRescue(preview);
    using var restored=new Store(Recovery.ActiveDatabase(deep));Eq(t,restored.Get(1)!.Due);
});
Check("0.6.0 migration preserves original schema backup, reminder fields, old pause, pending ID and audit data",()=>{
    var path=LegacyDatabase(4);
    using var store=new Store(path);
    Eq(t.AddDays(1),store.Get(1)!.Due);Eq("1,7",store.Get(1)!.LeadDays);Eq(1L,store.Get(1)!.LinkedNote);
    Eq("Çığ",store.GetNote(1)!.Content);Eq("Midnight",store.Setting("theme",""));Eq(1,store.History().Count);
    Eq<DateTimeOffset?>(null,store.CategoryPauses().Single().StartedAt);
    var p=store.Snapshot().Pending.Single();Eq(42L,p.Id);Eq(true,p.Moved&&p.Snoozed);Eq(U(t.AddMinutes(15)),p.AvailableAt);
    var old=Directory.GetFiles(Path.Combine(Path.GetDirectoryName(path)!,"Backups"),"Before-v5-*.db").Single();
    using(var c=FixtureConnection(old))
    {
        c.Open();using var cmd=c.CreateCommand();cmd.CommandText="PRAGMA user_version";Eq(4,Convert.ToInt32(cmd.ExecuteScalar()));
        cmd.CommandText="SELECT dismissed FROM lead_alerts WHERE reminder_id=1";Eq(1,Convert.ToInt32(cmd.ExecuteScalar()));
    }
    using var preview=Recovery.Prepare(old,path,U(t),utc);Eq(4,preview.Preview.SourceSchemaVersion);
    store.GenerateDue(U(t.AddDays(3)),utc);
    Eq(true,store.Ready(U(t.AddDays(3))).Any(x=>x.Id==42));Eq("ok",store.CheckIntegrity());
});
Check("Pausing a category preserves an earlier same-day alarm after extending and reopening",()=>Db((s,f)=>{
    var id=s.Save(R(t,RepeatKind.Weekly));
    s.GenerateDue(U(t),utc);var morning=s.Ready(U(t)).Single();s.RecordShown([morning],U(t));
    var start=U(t.AddHours(5)).AddMilliseconds(123);
    s.PauseCategory("Kişisel",t.Date.AddDays(2),start,utc);
    s.PauseCategory("Kişisel",t.Date.AddDays(3),U(t.AddDays(1)),utc);
    using var reopened=new Store(f);Eq<DateTimeOffset?>(start,reopened.CategoryPauses().Single().StartedAt);
    Eq(0,reopened.Ready(U(t.AddDays(1))).Count);
    reopened.GenerateDue(U(t.AddDays(3)),utc);Eq(morning,reopened.Ready(U(t.AddDays(3))).Single());
    Eq(0,reopened.RecordShown([morning],U(t.AddDays(3))));Eq(t.AddDays(7),reopened.Get(id)!.Due);
}));
Check("Pause preserves snoozes due before its start and skips only recurring alerts due within the pause",()=>Db((s,_)=>{
    var earlier=s.Save(R(t,RepeatKind.Weekly));var later=s.Save(R(t,RepeatKind.Weekly));
    s.GenerateDue(U(t),utc);
    foreach(var p in s.Ready(U(t)))s.Act(p.Id,AlarmAction.Snooze,U(t),p.ReminderId==earlier?U(t.AddHours(1)):U(t.AddHours(6)));
    s.PauseCategory("Kişisel",t.Date.AddDays(1),U(t.AddHours(5)),utc);s.GenerateDue(U(t.AddDays(1)),utc);
    Eq(earlier,s.Ready(U(t.AddDays(1))).Single().ReminderId);Eq(t.AddDays(7),s.Get(later)!.Due);
}));
Check("Moving the displayed occurrence twice keeps its identity and the following weekly date",()=>Db((s,f)=>{
    var id=s.Save(R(t,RepeatKind.Weekly));s.MoveOccurrence(s.Get(id)!,t.AddDays(-1),U(t.AddDays(-4)),utc);
    using var reopen=new Store(f);
    var before=reopen.Snapshot().Pending.Single();var week2=reopen.Get(id)!.Due;
    var target=OccurrenceTarget.First(reopen.Get(id)!,[before],utc)!;Eq(before.Id,target.PendingId);
    reopen.MoveOccurrence(reopen.Get(id)!,t.AddDays(1),U(t.AddDays(-4)),utc,target);
    var after=reopen.Snapshot().Pending.Single();Eq(before.Id,after.Id);Eq(t,after.ScheduledWall);Eq(U(t.AddDays(1)),after.AvailableAt);Eq(week2,reopen.Get(id)!.Due);
    Throws<InvalidOperationException>(()=>reopen.MoveOccurrence(reopen.Get(id)!,t.AddDays(2),U(t.AddDays(-4)),utc,target));
    reopen.GenerateDue(U(t.AddDays(7)),utc);Eq(2,reopen.Ready(U(t.AddDays(7))).Count);
}));
Check("One-off moved twice remains movable when there is no further scheduled date",()=>Db((s,_)=>{
    var id=s.Save(R(t));s.MoveOccurrence(s.Get(id)!,t.AddDays(1),U(t.AddDays(-1)),utc);
    s.MoveOccurrence(s.Get(id)!,t.AddDays(2),U(t.AddDays(-1)),utc);
    Eq(false,s.Get(id)!.Scheduled);Eq(0,s.Ready(U(t.AddDays(1))).Count);Eq(id,s.Ready(U(t.AddDays(2))).Single().ReminderId);
}));
Check("Dismissed moved reminder lead never regenerates when its main alarm is snoozed across restart",()=>Db((s,f)=>{
    var id=s.Save(R(t) with{LeadDays="1"});s.MoveOccurrence(s.Get(id)!,t.AddDays(2),U(t.AddDays(-3)),utc);
    s.GenerateDue(U(t.AddDays(1)),utc);var lead=s.Ready(U(t.AddDays(1))).Single();Eq(1,lead.LeadDays);
    s.Act(lead.Id,AlarmAction.Complete,U(t.AddDays(1)));s.GenerateDue(U(t.AddDays(2)),utc);
    var main=s.Ready(U(t.AddDays(2))).Single();s.Act(main.Id,AlarmAction.Snooze,U(t.AddDays(2)),U(t.AddDays(5)));
    using var reopened=new Store(f);reopened.GenerateDue(U(t.AddDays(4)),utc);Eq(0,reopened.Ready(U(t.AddDays(4))).Count);
    reopened.GenerateDue(U(t.AddDays(5)),utc);Eq(main.Id,reopened.Ready(U(t.AddDays(5))).Single().Id);
}));
Check("Yesterday and today have independent silent daily occurrences and Today finishes only today",()=>Db((s,f)=>{
    var day=t.Date;var id=s.Save(R(day,RepeatKind.Daily) with{DayOnly=true});
    s.GenerateDue(U(day),utc);var yesterday=s.Snapshot().Pending.Single();
    using var reopened=new Store(f);var now=U(day.AddDays(1).AddHours(12));reopened.GenerateDue(now,utc);reopened.GenerateDue(now,utc);
    var pending=reopened.Snapshot().Pending;Eq(2,pending.Count);Eq(0,reopened.Ready(now).Count);
    var today=OccurrenceTarget.First(reopened.Get(id)!,pending,utc,day.AddDays(1))!;Eq(U(day.AddDays(1)),today.At);
    reopened.Finish(id,false,now,utc,today);Eq(yesterday,reopened.Snapshot().Pending.Single());
    Eq<OccurrenceTarget?>(null,OccurrenceTarget.First(reopened.Get(id)!,reopened.Snapshot().Pending,utc,day.AddDays(1)));
    reopened.UndoCompletion();Eq(2,reopened.Snapshot().Pending.Count);
}));
Check("Silent daily catch-up honors exceptions and does not replay every missed day",()=>Db((s,_)=>{
    var day=t.Date;
    var active=s.Save(R(day,RepeatKind.Daily) with{DayOnly=true});
    var excepted=s.Save(R(day,RepeatKind.Daily) with{DayOnly=true,Exceptions=Schedule.FormatExceptions([day.AddDays(10)])});
    s.GenerateDue(U(day.AddDays(10)),utc);var pending=s.Snapshot().Pending;
    Eq(2,pending.Count(p=>p.ReminderId==active));Eq(1,pending.Count(p=>p.ReminderId==excepted));
    Eq(0,s.Ready(U(day.AddDays(10))).Count);
}));
Check("A stale warning card cannot dismiss a newer snooze of that same warning", () => Db((s, _) =>
{
    s.Save(R(t.AddDays(1)) with { LeadDays = "1" });
    s.GenerateDue(U(t), utc);
    var displayed = s.Ready(U(t)).Single();
    var later = U(t.AddHours(2));
    s.Act(displayed.Id, AlarmAction.Snooze, U(t), later, expected: displayed);
    Throws<InvalidOperationException>(() => s.Act(displayed.Id, AlarmAction.Complete, U(t), expected: displayed));
    Throws<InvalidOperationException>(() => s.Act(displayed.Id, AlarmAction.Complete, later, expected: displayed));
    var current = s.Ready(later).Single();
    Eq(later, current.AvailableAt);
    s.Act(current.Id, AlarmAction.Complete, later, expected: current);
    Eq(0, s.Ready(later).Count);
}));
foreach (bool snooze in new[] { false, true })
{
    Check($"Undo leaves the next week's {(snooze ? "snoozed" : "dismissed")} warning intact across restart", () => Db((s, file) =>
    {
        s.Save(R(t, RepeatKind.Weekly) with { LeadDays = "1" });
        s.GenerateDue(U(t), utc);
        var warningTime = U(t.AddDays(6));
        var previous = s.Ready(warningTime.AddMinutes(-2)).Single();
        s.Act(previous.Id, AlarmAction.Complete, warningTime.AddMinutes(-2), zone: utc);
        s.GenerateDue(warningTime, utc);
        var warning = s.Ready(warningTime).Single();
        Eq(1, warning.LeadDays);
        var later = warningTime.AddHours(4);
        s.Act(warning.Id, snooze ? AlarmAction.Snooze : AlarmAction.Complete, warningTime, snooze ? later : null);
        s.UndoCompletion();
        using var reopened = new Store(file);
        reopened.GenerateDue(warningTime.AddMinutes(2), utc);
        Eq(previous, reopened.Ready(warningTime.AddMinutes(2)).Single());
        var laterWarnings = reopened.Ready(later).Where(p => p.LeadDays > 0).ToArray();
        Eq(snooze ? 1 : 0, laterWarnings.Length);
        if (snooze) Eq(warning with { AvailableAt = later }, laterWarnings.Single());
    }));
}
Check("Undo drops a warning for a completion-based cycle that no longer exists", () => Db((s, _) =>
{
    s.Save(R(t, RepeatKind.Daily) with { AfterCompletion = true, LeadDays = "1" });
    s.GenerateDue(U(t), utc);
    var original = s.Ready(U(t)).Single();
    s.Act(original.Id, AlarmAction.Complete, U(t), zone: utc);
    s.GenerateDue(U(t), utc);
    Eq(1, s.Ready(U(t)).Single().LeadDays);
    s.UndoCompletion();
    Eq(original, s.Ready(U(t)).Single());
}));
Check("An untimed task can move to today in its local zone and stays silent after restart", () => Db((s, file) =>
{
    var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+5", TimeSpan.FromHours(5), "UTC+5", "UTC+5");
    var today = t.Date;
    var now = Schedule.ToUtc(today.AddMinutes(10), zone);
    var id = s.Save(R(today.AddDays(1)) with { DayOnly = true });
    Throws<ArgumentException>(() => s.MoveOccurrence(s.Get(id)!, today.AddDays(-1), now, zone));
    s.MoveOccurrence(s.Get(id)!, today, now, zone);
    using var reopened = new Store(file);
    reopened.GenerateDue(now, zone);
    var queued = reopened.Snapshot().Pending.Single();
    Eq(Schedule.ToUtc(today, zone), queued.AvailableAt);
    Eq(0, reopened.Ready(now).Count);
    foreach (bool dayTask in new[] { false, true })
    {
        var timed = reopened.Save(R(today.AddDays(1)) with { DayOnly = dayTask, DayAlert = dayTask });
        Throws<ArgumentException>(() => reopened.MoveOccurrence(reopened.Get(timed)!, today, now, zone));
    }
}));
Check("All old card actions are rejected during a category break and the alarm returns unchanged",()=>Db((s,f)=>
{
    s.Save(R(t));
    s.GenerateDue(U(t),utc);
    var card=s.Ready(U(t)).Single();
    using var settings=new Store(f);
    settings.PauseCategory(card.Category,t.Date.AddDays(1),U(t.AddMinutes(1)),utc);
    foreach(var action in new[]{AlarmAction.Complete,AlarmAction.Skip,AlarmAction.Snooze})
        Throws<InvalidOperationException>(()=>s.Act(card.Id,action,U(t.AddMinutes(2)),U(t.AddHours(1)),expected:card,requireReady:true));
    s.GenerateDue(U(t.AddDays(1)),utc);
    Eq(card,s.Ready(U(t.AddDays(1))).Single());
    s.Act(card.Id,AlarmAction.Complete,U(t.AddDays(1)),expected:card,requireReady:true);
    Eq(ReminderState.Completed,s.Get(card.ReminderId)!.State);
}));
Check("Moving a displayed alarm schedules new leads; snoozing it still suppresses them",()=>Db((s,file)=>
{
    var id=s.Save(R(t) with{LeadDays="1"});
    s.GenerateDue(U(t),utc);
    Eq(1,s.RecordShown(s.Ready(U(t)),U(t)));
    s.MoveOccurrence(s.Get(id)!,t.AddDays(4),U(t.AddMinutes(1)),utc);
    using var reopened=new Store(file);
    Eq(false,reopened.Snapshot().Pending.Single().Snoozed);
    reopened.GenerateDue(U(t.AddDays(3)),utc);
    Eq(1,reopened.Ready(U(t.AddDays(3))).Single().LeadDays);
    var at=U(t.AddDays(4));
    reopened.GenerateDue(at,utc);
    var card=reopened.Ready(at).Single();
    reopened.Act(card.Id,AlarmAction.Snooze,at,at.AddDays(2),utc,card,true);
    reopened.GenerateDue(at.AddDays(1),utc);
    Eq(0,reopened.Ready(at.AddDays(1)).Count);
    Eq(1,reopened.Ready(at.AddDays(2)).Count);
}));
foreach(var (hour,minute,kind,interval) in new[]{(6,15,RepeatKind.Minutes,5),(5,58,RepeatKind.Minutes,5),
    (5,15,RepeatKind.Hours,1),(5,15,RepeatKind.Minutes,5)})
{
    Check($"Relative {kind} at {hour}:{minute} UTC keeps its elapsed interval through the repeated hour",()=>Db((s,file)=>
    {
        var first=new DateTime(2027,11,7,0,30,0);
        var now=new DateTimeOffset(2027,11,7,hour,minute,0,TimeSpan.Zero);
        var at=kind==RepeatKind.Hours?now.AddHours(interval):now.AddMinutes(interval);
        var id=s.Save(R(first,kind,interval) with{AfterCompletion=true});
        s.GenerateDue(now,ny);
        var original=s.Ready(now).Single();
        s.Act(original.Id,AlarmAction.Complete,now,zone:ny,expected:original,requireReady:true);
        s.UndoCompletion();
        Eq(original,s.Ready(now).Single());
        Eq(1,s.Snapshot().Pending.Count);
        s.Finish(id,false,now,ny);
        using var reopened=new Store(file);
        var target=OccurrenceTarget.First(reopened.Get(id)!,reopened.Snapshot().Pending,ny);
        Eq(at,target!.At);
        reopened.GenerateDue(at.AddSeconds(-1),ny);
        Eq(0,reopened.Ready(at.AddSeconds(-1)).Count);
        reopened.GenerateDue(at,ny);
        var next=reopened.Ready(at).Single();
        Eq(at,next.AvailableAt);
        Eq(false,next.Snoozed);
        Eq(TimeZoneInfo.ConvertTime(at,ny).DateTime,next.ScheduledWall);
    }));
}
Check("Agenda preserves the month interval for the nth weekday",()=>Db((s,_)=>
{
    var monday=new DateTime(2027,1,11,9,0,0);
    var id=s.Save(R(monday,RepeatKind.MonthlyNthWeekday));
    var monthly=s.Get(id)!;
    var first=s.AgendaText();
    s.Save(monthly with{Interval=2});
    var second=s.AgendaText();
    Eq(true,second.Contains("Her 2 ayda bir") && !first.Contains("Her 2 ayda bir"));
    Eq(true,first.Contains("2. Pazartesi") && second.Contains("2. Pazartesi"));
}));
NoteTests.Run(Check,temp);
WorkerTests.Run(Check,temp);
BackupTests.Run(Check,temp);
TransferTests.Run(Check,temp);
RecoveryTests.Run(Check,temp);
AlarmAudioTests.Run(Check,temp);

try{Directory.Delete(temp,true);}catch{}
Console.WriteLine($"{count-failed}/{count} passed; {failed} failed.");return failed==0?0:1;
