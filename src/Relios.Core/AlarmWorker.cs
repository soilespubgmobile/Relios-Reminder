namespace Relios.Core;

// A single worker, independent of the WPF dispatcher. No network, no service installation.
// The persistent database is the source of truth. UI notification delivery can be retried safely.
public sealed class AlarmWorker : IDisposable
{
    private readonly Store store;
    private readonly TimeProvider clock;
    private readonly Func<TimeZoneInfo> zone;
    private readonly Action<List<PendingAlarm>,bool> publish;
    private readonly Action<Exception> error;
    private readonly Action<Exception>? maintenanceError;
    private readonly Func<DateTime,CancellationToken,Task> backup;
    private readonly CancellationTokenSource stop=new();
    private readonly SemaphoreSlim signal=new(0,1);
    private readonly Task task;
    private int disposed;
    private string? maintenanceIssue;
    private long lastSuccessfulScanTicks;
    public string? MaintenanceIssue => Volatile.Read(ref maintenanceIssue);
    public DateTimeOffset? LastSuccessfulScanUtc
    {get{long ticks=Interlocked.Read(ref lastSuccessfulScanTicks);return ticks==0 ? null : new DateTimeOffset(ticks,TimeSpan.Zero);}}
    public AlarmWorker(Store store,Action<List<PendingAlarm>,bool> publish,Action<Exception> error,TimeProvider? clock=null,Func<TimeZoneInfo>? zone=null,Action<Exception>? maintenanceError=null,Func<DateTime,CancellationToken,Task>? backup=null)
    {
        this.store=store;this.publish=publish;this.error=error;this.maintenanceError=maintenanceError;this.clock=clock??TimeProvider.System;this.zone=zone??(()=>TimeZoneInfo.Local);
        this.backup=backup??((day,token)=>{store.DailyBackup(day,token);return Task.CompletedTask;});
        task=Task.Run(Run);
    }
    public void Wake(){try{signal.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}}
    private async Task Run()
    {
        bool hadError=false;int delay=1000;DateTime backupDay=DateTime.MinValue;
        long lastBackupAttempt=0;bool attemptedBackup=false;
        Task<DateTime>? maintenance=null;
        try
        {
          while(!stop.IsCancellationRequested)
          {
            if(maintenance is { IsCompleted:true })
            {
                try{backupDay=await maintenance.ConfigureAwait(false);Volatile.Write(ref maintenanceIssue,null);}
                catch(OperationCanceledException) when(stop.IsCancellationRequested){break;}
                catch(Exception ex){ReportMaintenance(ex);}
                maintenance=null;
            }
            try
            {
                var now=clock.GetUtcNow();bool changed=store.GenerateDue(now,zone());publish(store.Ready(now),changed||hadError);
                Interlocked.Exchange(ref lastSuccessfulScanTicks,now.UtcTicks);hadError=false;delay=1000;
                var day=TimeZoneInfo.ConvertTime(now,zone()).Date;
                if(maintenance is null && day!=backupDay && store.Setting("auto_backup","1")=="1" &&
                    (!attemptedBackup || clock.GetElapsedTime(lastBackupAttempt)>=TimeSpan.FromMinutes(10)))
                {
                    lastBackupAttempt=clock.GetTimestamp();attemptedBackup=true;
                    maintenance=Task.Run(async()=>{await backup(day,stop.Token).ConfigureAwait(false);return day;},stop.Token);
                }
            }
            catch(Exception ex){hadError=true;delay=Math.Min(30000,Math.Max(2000,delay*2));try{error(ex);}catch{}}
            try{await signal.WaitAsync(delay,stop.Token).ConfigureAwait(false);}catch(OperationCanceledException){break;}
          }
        }
        finally
        {
            // Own and observe maintenance until completion. Store disposal/restoration can then
            // close its connection without a concurrent copy or a late status update.
            if(maintenance is not null)
                try{await maintenance.ConfigureAwait(false);}catch(OperationCanceledException) when(stop.IsCancellationRequested){}catch(Exception ex){ReportMaintenance(ex);}
        }
    }
    private void ReportMaintenance(Exception ex)
    {
        Volatile.Write(ref maintenanceIssue,"Yedekleme bakımı tamamlanamadı; 10 dakika sonra tekrar denenecek.");
        try{maintenanceError?.Invoke(new IOException("Relios günlük yedeği alınamadı: "+ex.Message,ex));}catch{}
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;stop.Cancel();
        // Cancellation also stops maintenance between its bounded copy steps. Callbacks only
        // enqueue UI work; they never wait for the UI, so joining cannot deadlock the dispatcher.
        try{task.GetAwaiter().GetResult();}finally{stop.Dispose();signal.Dispose();}
    }
}
