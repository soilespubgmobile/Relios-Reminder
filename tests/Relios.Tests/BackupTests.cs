using Microsoft.Data.Sqlite;
using Relios.Core;

internal static class BackupTests
{
    internal static void Run(Action<string,Action> check,string temp)
    {
        check("Cancelled integrity and diagnostic requests leave the live store usable",()=>
        {
            var folder=Folder(temp);using var store=new Store(Path.Combine(folder,"reminders.db"));using var cancellation=new CancellationTokenSource();cancellation.Cancel();
            try{store.CheckIntegrity(cancellation.Token);throw new Exception("Integrity check ignored cancellation.");}catch(OperationCanceledException){}
            try{store.DiagnosticReport(cancellation.Token);throw new Exception("Diagnostic report ignored cancellation.");}catch(OperationCanceledException){}
            var now=new DateTime(2026,12,7,9,0,0);store.Save(new Reminder{Title="After cancelled inspection",Anchor=now,Due=now});
            if(store.CheckIntegrity()!="ok" || !store.DiagnosticReport().Contains("Hatırlatma sayısı: 1",StringComparison.Ordinal))
                throw new Exception("Inspection cancellation damaged the connection or report.");
        });
        check("Incremental backup permits alarm writes and captures one consistent snapshot",()=>
        {
            var folder=Folder(temp);using var store=new Store(Path.Combine(folder,"reminders.db"));
            AddPayload(store.DatabasePath);
            var now=new DateTime(2026,12,7,9,0,0);
            store.Save(new Reminder{Title="Before backup",Anchor=now.AddDays(1),Due=now.AddDays(1)});
            var target=Path.Combine(folder,"snapshot.db");
            using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
            int called=0;
            var progress=new InlineProgress(p=>
            {
                if(Interlocked.Increment(ref called)!=1)return;
                if(p.TotalPages<=p.CopiedPages)throw new Exception("Fixture must exercise a partial native copy.");
                entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new Exception("Test did not release backup.");
            });
            var copy=store.BackupAsync(target,progress:progress);
            try
            {
                if(!entered.Wait(TimeSpan.FromSeconds(5)))throw new Exception("Backup did not reach its first chunk.");
                var write=Task.Run(()=>
                {
                    store.Save(new Reminder{Title="During backup",Anchor=now,Due=now});
                    store.GenerateDue(new DateTimeOffset(now,TimeSpan.Zero),TimeZoneInfo.Utc);
                    if(store.Ready(new DateTimeOffset(now,TimeSpan.Zero)).Count!=1)throw new Exception("Alarm not ready during backup.");
                });
                if(!write.Wait(TimeSpan.FromSeconds(3)))throw new Exception("Backup holds the shared store or writer lock.");
                write.GetAwaiter().GetResult();
            }
            finally{release.Set();copy.GetAwaiter().GetResult();}
            using var restored=new Store(target);
            if(restored.Load().Count!=1 || restored.Load().Single().Title!="Before backup" || restored.CheckIntegrity()!="ok")
                throw new Exception("Backup mixed records from different snapshots.");
            if(store.LastSuccessfulBackupUtc is null)throw new Exception("Successful backup time missing.");
            using var reopened=new Store(store.DatabasePath);
            if(reopened.LastSuccessfulBackupUtc!=store.LastSuccessfulBackupUtc)throw new Exception("Backup status did not persist.");
        });

        check("Cancellation during a native backup never publishes an incomplete file",()=>
        {
            var folder=Folder(temp);using var store=new Store(Path.Combine(folder,"reminders.db"));AddPayload(store.DatabasePath);
            using var cancel=new CancellationTokenSource();
            var target=Path.Combine(folder,"cancelled.db");bool partial=false;
            var progress=new InlineProgress(p=>{partial|=p.CopiedPages<p.TotalPages;cancel.Cancel();});
            try{store.BackupAsync(target,cancel.Token,progress).GetAwaiter().GetResult();throw new Exception("Copy ignored cancellation.");}
            catch(OperationCanceledException){}
            if(!partial)throw new Exception("Cancellation did not exercise an incomplete copy.");
            if(File.Exists(target) || Directory.EnumerateFiles(folder,".Relios-backup-*").Any())throw new Exception("Partial backup remained visible.");
            if(store.LastSuccessfulBackupUtc is not null || store.CheckIntegrity()!="ok")throw new Exception("Cancellation changed success status or live data.");
            store.Backup(target);
            using var reopened=new Store(target);if(reopened.CheckIntegrity()!="ok")throw new Exception("A fresh retry did not succeed.");
        });

        check("Corrupt same-day backup is replaced only by a newly verified separate copy",()=>
        {
            var folder=Folder(temp);using var store=new Store(Path.Combine(folder,"reminders.db"));var day=new DateTime(2026,12,7);
            store.DailyBackup(day);
            var backupFolder=Path.Combine(folder,"Backups");var first=Directory.EnumerateFiles(backupFolder,"Relios-Daily-*.db").Single();
            File.WriteAllText(first,"damaged existing snapshot");
            store.DailyBackup(day);
            var copies=Directory.EnumerateFiles(backupFolder,"Relios-Daily-*.db").ToList();
            if(copies.Count!=2 || File.ReadAllText(first)!="damaged existing snapshot")throw new Exception("Damaged original was overwritten or no replacement made.");
            var replacement=copies.Single(x=>x!=first);using(var valid=new Store(replacement))if(valid.CheckIntegrity()!="ok")throw new Exception("Replacement is invalid.");
            store.DailyBackup(day);
            if(Directory.EnumerateFiles(backupFolder,"Relios-Daily-*.db").Count()!=2)throw new Exception("A healthy same-day snapshot was unnecessarily duplicated.");
        });

        check("Backup retention follows successful sequence across backwards clock changes",()=>
        {
            var folder=Folder(temp);using var store=new Store(Path.Combine(folder,"reminders.db"));
            var future=new DateTime(2035,1,1);
            for(int i=0;i<33;i++)store.DailyBackup(future.AddDays(i));
            var backupFolder=Path.Combine(folder,"Backups");
            var unrelated=Path.Combine(backupFolder,"personal.txt");File.WriteAllText(unrelated,"preserve");
            var invalid=Path.Combine(backupFolder,"Relios-Daily-20261340.db");File.WriteAllText(invalid,"preserve");
            var past=new DateTime(2020,1,1);store.DailyBackup(past);
            var copies=Directory.EnumerateFiles(backupFolder,"Relios-Daily-*-????????.db").ToList();
            if(copies.Count!=30)throw new Exception("Retention did not keep thirty sequenced snapshots.");
            var newest=copies.Single(x=>x.EndsWith("-20200101.db",StringComparison.Ordinal));
            using(var restored=new Store(newest))if(restored.CheckIntegrity()!="ok")throw new Exception("Newest successful snapshot was pruned.");
            if(File.ReadAllText(unrelated)!="preserve" || File.ReadAllText(invalid)!="preserve")throw new Exception("Unmanaged files were touched.");
        });

        check("A restored generation receives a fresh backup even on the same calendar day",()=>
        {
            var folder=Folder(temp);using var store=new Store(Path.Combine(folder,"reminders.db"));var day=new DateTime(2026,12,7);
            store.DailyBackup(day);store.SetSetting("relios_restore_id",Guid.NewGuid().ToString("N"));store.DailyBackup(day);
            var files=Directory.EnumerateFiles(Path.Combine(folder,"Backups"),"Relios-Daily-*.db").OrderBy(x=>x,StringComparer.Ordinal).ToList();
            if(files.Count!=2)throw new Exception("Restore reused the pre-restore snapshot.");
            using var newest=new Store(files.Last());
            if(newest.Setting("relios_restore_id","")!=store.Setting("relios_restore_id",""))throw new Exception("New backup has the wrong restored generation.");
        });
    }

    private static string Folder(string temp)
    {var folder=Path.Combine(temp,"backup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);return folder;}
    private static void AddPayload(string file)
    {
        using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());connection.Open();
        using var command=connection.CreateCommand();command.CommandText="CREATE TABLE backup_fixture(content BLOB); INSERT INTO backup_fixture VALUES(zeroblob(1048576));";command.ExecuteNonQuery();
    }
    private sealed class InlineProgress(Action<BackupProgress> report) : IProgress<BackupProgress>
    {public void Report(BackupProgress value)=>report(value);}
}
