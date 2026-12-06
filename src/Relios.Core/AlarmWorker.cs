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
    private readonly CancellationTokenSource stop=new();
    private readonly SemaphoreSlim signal=new(0,1);
    private readonly Task task;
    private int disposed;
    private string? maintenanceIssue;
    public string? MaintenanceIssue => Volatile.Read(ref maintenanceIssue);
    public AlarmWorker(Store store,Action<List<PendingAlarm>,bool> publish,Action<Exception> error,TimeProvider? clock=null,Func<TimeZoneInfo>? zone=null,Action<Exception>? maintenanceError=null)
    {
        this.store=store;this.publish=publish;this.error=error;this.maintenanceError=maintenanceError;this.clock=clock??TimeProvider.System;this.zone=zone??(()=>TimeZoneInfo.Local);
        task=Task.Run(Run);
    }
    public void Wake(){try{signal.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}}
    private async Task Run()
    {
        bool hadError=false;int delay=1000;DateTime backupDay=DateTime.MinValue;
        long lastBackupAttempt=0;bool attemptedBackup=false;
        while(!stop.IsCancellationRequested)
        {
            try
            {
                var now=clock.GetUtcNow();bool changed=store.GenerateDue(now,zone());publish(store.Ready(now),changed||hadError);hadError=false;delay=1000;
                var day=TimeZoneInfo.ConvertTime(now,zone()).Date;
                if(day!=backupDay && store.Setting("auto_backup","1")=="1" &&
                    (!attemptedBackup || clock.GetElapsedTime(lastBackupAttempt)>=TimeSpan.FromMinutes(10)))
                {
                    lastBackupAttempt=clock.GetTimestamp();attemptedBackup=true;
                    try{store.DailyBackup(day);backupDay=day;Volatile.Write(ref maintenanceIssue,null);}
                    catch(Exception ex)
                    {
                        // Keep the UI message short and independent of exception paths or personal data.
                        Volatile.Write(ref maintenanceIssue,"Günlük yedek alınamadı; 10 dakika sonra tekrar denenecek.");
                        try{maintenanceError?.Invoke(new IOException("Relios günlük yedeği alınamadı: "+ex.Message,ex));}catch{}
                    }
                }
            }
            catch(Exception ex){hadError=true;delay=Math.Min(30000,Math.Max(2000,delay*2));try{error(ex);}catch{}}
            try{await signal.WaitAsync(delay,stop.Token).ConfigureAwait(false);}catch(OperationCanceledException){break;}
        }
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;stop.Cancel();
        // Callbacks only enqueue UI work; they never wait for the UI, so joining is safe.
        try{task.GetAwaiter().GetResult();}finally{stop.Dispose();signal.Dispose();}
    }
}
