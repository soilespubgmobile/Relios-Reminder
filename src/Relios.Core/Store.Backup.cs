using Microsoft.Data.Sqlite;
using System.Globalization;
using SQLitePCL;

namespace Relios.Core;

public readonly record struct BackupProgress(int CopiedPages,int TotalPages);

public sealed partial class Store
{
    private readonly SemaphoreSlim backupSerial=new(1,1);
    private readonly CancellationTokenSource backupStop=new();
    private int backupStopping;
    internal const string LastBackupKey="backup_last_success_utc";
    private const string DailyPrefix="Relios-Daily-";
    public string DatabasePath=>file;

    public DateTimeOffset? LastSuccessfulBackupUtc =>
        DateTimeOffset.TryParse(Setting(LastBackupKey,""),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var value)
            ? value.ToUniversalTime() : null;

    // The database connection belongs to this operation. No long copy holds the UI/alarm Store gate.
    public Task BackupAsync(string target,CancellationToken cancellationToken=default,IProgress<BackupProgress>? progress=null)=>
        Task.Run(()=>Backup(target,cancellationToken,progress),cancellationToken);

    public void Backup(string target,CancellationToken cancellationToken=default,IProgress<BackupProgress>? progress=null)
    {
        WithBackupLock(cancellationToken,token=>
        {
            CopyDatabase(file,target,token,progress);
            SetSetting(LastBackupKey,Utc(DateTimeOffset.UtcNow));
        });
    }

    public void DailyBackup(DateTime day,CancellationToken cancellationToken=default)
    {
        if(Setting("auto_backup","1")!="1")return;
        WithBackupLock(cancellationToken,token=>
        {
            var folder=Path.Combine(Path.GetDirectoryName(file)!,"Backups");
            Directory.CreateDirectory(folder);
            var backups=DailyFiles(folder);
            var newest=backups.FirstOrDefault();
            int schemaVersion;lock(gate)schemaVersion=Convert.ToInt32(Scalar("PRAGMA user_version;"),CultureInfo.InvariantCulture);
            // Only reuse the newest snapshot, after checking the actual file. Returning to an
            // earlier calendar date therefore makes a new snapshot rather than reviving an old one.
            if(newest is not null && newest.Day==day.Date && ValidSnapshot(newest.Path,schemaVersion,Setting("relios_restore_id",""),token))
            {
                PruneDaily(backups,newest.Path,token);
                return;
            }
            long sequence=checked((backups.Count==0 ? 0 : backups.Max(x=>x.Sequence))+1);
            var target=Path.Combine(folder,DailyPrefix+sequence.ToString("D20",CultureInfo.InvariantCulture)+"-"+day.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".db");
            CopyDatabase(file,target,token);
            SetSetting(LastBackupKey,Utc(DateTimeOffset.UtcNow));
            // A verified, closed new copy is published before any older copy is retired.
            PruneDaily(DailyFiles(folder),target,token);
        });
    }

    private void WithBackupLock(CancellationToken caller,Action<CancellationToken> action)
    {
        if(Volatile.Read(ref backupStopping)!=0)throw new ObjectDisposedException(nameof(Store));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(caller,backupStop.Token);
        backupSerial.Wait(linked.Token);
        try{linked.Token.ThrowIfCancellationRequested();action(linked.Token);}
        finally{backupSerial.Release();}
    }

    private void CancelAndWaitForBackups()
    {
        if(Interlocked.Exchange(ref backupStopping,1)==0)backupStop.Cancel();
        // Cancellation is checked between small native backup steps and interrupts validation.
        // Waiting before db.Dispose also prevents a late status write into a closed connection.
        backupSerial.Wait();backupSerial.Release();
    }

    internal static void CopyDatabase(string sourcePath,string target,CancellationToken token=default,IProgress<BackupProgress>? progress=null)
    {
        token.ThrowIfCancellationRequested();
        target=Path.GetFullPath(target);
        if(File.Exists(target))throw new IOException("Yedek dosyası zaten var.");
        var folder=Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        var temporary=Path.Combine(folder,".Relios-backup-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var reserve=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
            using(var source=ReadOnlyConnection(sourcePath))
            using(var destination=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=DatabaseFileName(temporary),Vfs=FileVfs,Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=1}.ToString()))
            {
                source.Open();destination.Open();
                using(var options=destination.CreateCommand())
                {options.CommandText="PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA busy_timeout=100;";options.ExecuteNonQuery();}
                // A WAL read snapshot permits writes on the application's independent connection
                // while keeping this backup internally consistent even under frequent changes.
                using var snapshot=source.BeginTransaction(deferred:true);
                using(var establish=source.CreateCommand())
                {establish.Transaction=snapshot;establish.CommandText="SELECT COUNT(*) FROM sqlite_master;";establish.ExecuteScalar();}
                CopySnapshot(source,destination,token,progress);
                using(var mode=destination.CreateCommand())
                {mode.CommandText="PRAGMA journal_mode=DELETE;";mode.ExecuteNonQuery();}
                VerifySnapshot(destination,token);
            }
            token.ThrowIfCancellationRequested();
            using(var flush=new FileStream(temporary,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))flush.Flush(true);
            token.ThrowIfCancellationRequested();
            File.Move(temporary,target,false);
        }
        finally
        {
            foreach(var suffix in new[]{"","-journal","-wal","-shm"})
                try{File.Delete(temporary+suffix);}catch{}
        }
    }

    // Shared with recovery: caller owns both connections and any stable source read transaction.
    // SQLite itself owns the destination transaction; disposing an incomplete backup rolls it back.
    internal static void CopySnapshot(SqliteConnection source,SqliteConnection destination,CancellationToken token=default,IProgress<BackupProgress>? progress=null)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var effective=deadline.Token;
        using var interrupt=effective.Register(()=>raw.sqlite3_interrupt(destination.Handle!));
        try
        {
            effective.ThrowIfCancellationRequested();
            using var backup=raw.sqlite3_backup_init(destination.Handle!,"main",source.Handle!,"main");
            if(backup.IsInvalid)throw SqliteBackupError(raw.sqlite3_errcode(destination.Handle!));
            while(true)
            {
                effective.ThrowIfCancellationRequested();
                int rc=raw.sqlite3_backup_step(backup,64);
                if(rc is raw.SQLITE_OK or raw.SQLITE_DONE)
                {int total=raw.sqlite3_backup_pagecount(backup);progress?.Report(new(total-raw.sqlite3_backup_remaining(backup),total));}
                if(rc==raw.SQLITE_DONE)break;
                if(rc!=raw.SQLITE_OK && rc!=raw.SQLITE_BUSY && rc!=raw.SQLITE_LOCKED)
                {effective.ThrowIfCancellationRequested();throw SqliteBackupError(rc);}
                // Yield between bounded chunks. Waiting on the token also makes shutdown prompt.
                if(effective.WaitHandle.WaitOne(rc==raw.SQLITE_OK ? 1 : 25))effective.ThrowIfCancellationRequested();
            }
            int finish=raw.sqlite3_backup_finish(backup);
            if(finish!=raw.SQLITE_OK)throw SqliteBackupError(finish);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {throw new TimeoutException("Yedekleme süre sınırında tamamlanamadı; mevcut veriler korundu.");}
    }

    private static SqliteException SqliteBackupError(int code)=>new("Yedekleme veritabanı işlemi tamamlanamadı ("+code.ToString(CultureInfo.InvariantCulture)+").",code);
    private static SqliteConnection ReadOnlyConnection(string path)=>new(new SqliteConnectionStringBuilder
        {DataSource=DatabaseFileName(path),Vfs=FileVfs,Mode=SqliteOpenMode.ReadOnly,Cache=SqliteCacheMode.Private,Pooling=false,DefaultTimeout=1}.ToString());

    private static void VerifySnapshot(SqliteConnection connection,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var interrupt=token.Register(()=>raw.sqlite3_interrupt(connection.Handle!));
        raw.sqlite3_progress_handler(connection.Handle!,1000,_=>token.IsCancellationRequested ? 1 : 0,null);
        try
        {
            using(var verify=connection.CreateCommand())
            {
                verify.CommandText="PRAGMA quick_check;";
                if(!string.Equals(verify.ExecuteScalar() as string,"ok",StringComparison.Ordinal))throw new IOException("Yedek bütünlük kontrolünü geçemedi.");
            }
            using(var foreignKeys=connection.CreateCommand())
            {foreignKeys.CommandText="PRAGMA foreign_key_check;";using var reader=foreignKeys.ExecuteReader();if(reader.Read())throw new IOException("Yedekteki kayıt ilişkileri geçersiz.");}
            using var shape=connection.CreateCommand();
            shape.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('reminders','settings','history');";
            if(Convert.ToInt32(shape.ExecuteScalar(),CultureInfo.InvariantCulture)!=3)throw new IOException("Bu dosya bir Relios yedeği değil.");
        }
        catch(SqliteException) when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        finally{raw.sqlite3_progress_handler(connection.Handle!,0,null,null);}
        token.ThrowIfCancellationRequested();
    }

    private static bool ValidSnapshot(string path,int schemaVersion,string restoreGeneration,CancellationToken token)
    {
        try
        {
            using var connection=ReadOnlyConnection(path);connection.Open();VerifySnapshot(connection,token);
            using(var version=connection.CreateCommand())
            {version.CommandText="PRAGMA user_version;";if(Convert.ToInt32(version.ExecuteScalar(),CultureInfo.InvariantCulture)!=schemaVersion)return false;}
            using var generation=connection.CreateCommand();generation.CommandText="SELECT value FROM settings WHERE key='relios_restore_id';";
            return string.Equals(generation.ExecuteScalar() as string??"",restoreGeneration,StringComparison.Ordinal);
        }
        catch(Exception ex) when(ex is SqliteException or IOException){return false;}
    }

    private sealed record DailyFile(string Path,long Sequence,DateTime Day);
    private static List<DailyFile> DailyFiles(string folder)
    {
        var files=new List<DailyFile>();
        foreach(var path in Directory.EnumerateFiles(folder,DailyPrefix+"*.db",SearchOption.TopDirectoryOnly))
        {
            var name=Path.GetFileNameWithoutExtension(path);
            if(!name.StartsWith(DailyPrefix,StringComparison.Ordinal))continue;
            var value=name[DailyPrefix.Length..];long sequence=0;string date;
            if(value.Length==8)date=value;
            else if(value.Length==29 && value[20]=='-' &&
                long.TryParse(value[..20],NumberStyles.None,CultureInfo.InvariantCulture,out sequence) && sequence>0)date=value[21..];
            else continue;
            if(DateTime.TryParseExact(date,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))files.Add(new(path,sequence,day));
        }
        // Legacy copies predate sequence-based copies. Their original files are never rewritten.
        return files.OrderByDescending(x=>x.Sequence).ThenByDescending(x=>x.Day).ThenBy(x=>x.Path,StringComparer.Ordinal).ToList();
    }

    private static void PruneDaily(List<DailyFile> files,string protectedPath,CancellationToken token)
    {
        var keep=files.Where(x=>!string.Equals(x.Path,protectedPath,StringComparison.OrdinalIgnoreCase)).Take(29).Select(x=>x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        keep.Add(protectedPath);
        foreach(var item in files)
        {token.ThrowIfCancellationRequested();if(!keep.Contains(item.Path))File.Delete(item.Path);}
    }
}
