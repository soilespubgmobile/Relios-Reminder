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
    if(version==2)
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

NoteTests.Run(Check,temp);
WorkerTests.Run(Check,temp);
BackupTests.Run(Check,temp);
TransferTests.Run(Check,temp);
RecoveryTests.Run(Check,temp);
AlarmAudioTests.Run(Check,temp);

try{Directory.Delete(temp,true);}catch{}
Console.WriteLine($"{count-failed}/{count} passed; {failed} failed.");return failed==0?0:1;
