using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace Relios.App;

// Per-user/session Windows kernel objects only. No sockets, listener port or persistent file.
// The mutex stays owned by the creating UI thread until that thread disposes this instance.
internal sealed class LocalInstance : IDisposable
{
    private readonly Mutex mutex;
    private EventWaitHandle? activation;
    private MemoryMappedFile? identity;
    private RegisteredWaitHandle? registration;
    private int disposed;
    internal bool IsPrimary { get; }
    internal string Name { get; }

    internal LocalInstance(string name, Action activated)
    {
        Name = name;
        mutex = new Mutex(false, name);
        try
        {
            try { IsPrimary = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { IsPrimary = true; }
            if (!IsPrimary) return;
            identity = MemoryMappedFile.CreateOrOpen(name + "_Owner", sizeof(int));
            using (var view = identity.CreateViewAccessor()) view.Write(0, Environment.ProcessId);
            activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + "_Open");
            registration = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) =>
            {
                if (Volatile.Read(ref disposed) == 0)
                {
                    try { activated(); }
                    catch (Exception ex) { App.Log(ex); }
                }
            }, null, Timeout.Infinite, false);
        }
        catch { Dispose(); throw; }
    }

    internal static bool SignalExisting(string name, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            try
            {
                using var map = MemoryMappedFile.OpenExisting(name + "_Owner", MemoryMappedFileRights.Read);
                using var view = map.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read);
                int processId = view.ReadInt32(0);
                using var signal = EventWaitHandle.OpenExisting(name + "_Open");
                // Grant foreground permission only to the existing Relios process.
                // Windows may still refuse focus; the window is shown in either case.
                if (processId > 0) AllowSetForegroundWindow((uint)processId);
                return signal.Set();
            }
            catch (FileNotFoundException) { }
            catch (WaitHandleCannotBeOpenedException) { }
            if (elapsed.Elapsed >= timeout) return false;
            Thread.Sleep(25); // Only a secondary startup; permits the first process to finish initialization.
        } while (true);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        registration?.Unregister(null);
        activation?.Dispose();
        identity?.Dispose();
        if (IsPrimary) mutex.ReleaseMutex();
        mutex.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
