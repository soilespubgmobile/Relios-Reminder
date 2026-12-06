using Relios.Core;

internal static class WorkerTests
{
    internal static void Run(Action<string,Action> check,string temp)
    {
        check("Backup failure does not stop alarms and retries after ten monotonic minutes",()=>
        {
            var folder=Path.Combine(temp,"worker-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var path=Path.Combine(folder,"reminders.db");
            using var store=new Store(path);
            var now=new DateTimeOffset(2026,12,7,9,0,0,TimeSpan.Zero);
            var clock=new ManualClock(now);
            var backupFolder=Path.Combine(folder,"Backups");
            File.WriteAllText(backupFolder,"force maintenance failure");
            using var failed=new ManualResetEventSlim();
            using var delivered=new ManualResetEventSlim();
            int schedulerErrors=0;
            using(var worker=new AlarmWorker(store,(alarms,_)=>{if(alarms.Count==1)delivered.Set();},
                _=>Interlocked.Increment(ref schedulerErrors),clock,()=>TimeZoneInfo.Utc,_=>failed.Set()))
            {
                if(!failed.Wait(TimeSpan.FromSeconds(5)))throw new Exception("No maintenance failure was reported.");
                var issue=worker.MaintenanceIssue;
                if(string.IsNullOrWhiteSpace(issue) || issue.Length>160)
                    throw new Exception("Maintenance failure has no bounded user-visible status.");
                File.Delete(backupFolder);
                clock.Advance(TimeSpan.FromMinutes(10));
                var wall=clock.GetUtcNow().UtcDateTime;
                store.Save(new Reminder{Title="After backup failure",Anchor=wall,Due=wall});
                worker.Wake();
                if(!delivered.Wait(TimeSpan.FromSeconds(5)))throw new Exception("Alarm was not delivered after backup failure.");
                var backup=Path.Combine(backupFolder,"Relios-Daily-20261207.db");
                if(!SpinWait.SpinUntil(()=>File.Exists(backup) && worker.MaintenanceIssue is null,TimeSpan.FromSeconds(5)))
                    throw new Exception("Daily backup was not retried or its failure status did not clear.");
                using var restored=new Store(backup);
                if(restored.CheckIntegrity()!="ok" || restored.Snapshot().Pending.Count!=1)throw new Exception("Retry backup is incomplete.");
                if(Volatile.Read(ref schedulerErrors)!=0)throw new Exception("Maintenance failure escaped into alarm scheduling.");
            }
            // Disposal must finish the worker before its database can safely close.
            if(store.Ready(clock.GetUtcNow()).Count!=1)throw new Exception("Pending alarm was lost on worker shutdown.");
        });
    }

    private sealed class ManualClock : TimeProvider
    {
        private long utcTicks;
        private long stamp;
        internal ManualClock(DateTimeOffset now)=>utcTicks=now.UtcTicks;
        public override DateTimeOffset GetUtcNow()=>new(Interlocked.Read(ref utcTicks),TimeSpan.Zero);
        public override long GetTimestamp()=>Interlocked.Read(ref stamp);
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        internal void Advance(TimeSpan amount){Interlocked.Add(ref utcTicks,amount.Ticks);Interlocked.Add(ref stamp,amount.Ticks);}
    }
}
