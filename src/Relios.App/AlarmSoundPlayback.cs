using System;
using System.Windows;
using System.Windows.Media;

namespace Relios.App;

// The application and its isolated UI tests share the same request boundary.
// A preview is explicit and uses the supplied volume; there is no system beep.
internal interface IAlarmSoundPlayback : IDisposable
{
    event Action<Exception>? Failed;
    event Action? Ended;
    void Play(string path, double volume);
    void Stop();
}

internal sealed class AlarmSoundPlayback : IAlarmSoundPlayback
{
    private MediaPlayer? player;
    private EventHandler? endedHandler;
    private EventHandler<ExceptionEventArgs>? failedHandler;
    private bool disposed;

    public event Action<Exception>? Failed;
    public event Action? Ended;

    public void Play(string path, double volume)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!double.IsFinite(volume) || volume < 0 || volume > 1)
            throw new ArgumentOutOfRangeException(nameof(volume));
        Stop();
        if (volume == 0) return;
        var current = new MediaPlayer { Volume = volume };
        player = current;
        endedHandler = (_, _) => OnEnded(current);
        failedHandler = (_, args) => OnFailed(current, args.ErrorException);
        current.MediaEnded += endedHandler;
        current.MediaFailed += failedHandler;
        try
        {
            current.Open(new Uri(path, UriKind.Absolute));
            current.Play();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        var previous = player;
        player = null;
        var previousEnded = endedHandler;
        var previousFailed = failedHandler;
        endedHandler = null;
        failedHandler = null;
        if (previous == null) return;
        previous.MediaEnded -= previousEnded;
        previous.MediaFailed -= previousFailed;
        // Detach before closing so queued events from an older sound cannot
        // change the state of a newer preview or alarm.
        try { previous.Stop(); }
        catch (Exception ex) { App.Log(ex); }
        try { previous.Close(); }
        catch (Exception ex) { App.Log(ex); }
    }

    private void OnEnded(MediaPlayer endedPlayer)
    {
        if (!ReferenceEquals(endedPlayer, player)) return;
        Stop();
        Ended?.Invoke();
    }

    private void OnFailed(MediaPlayer failedPlayer, Exception error)
    {
        if (!ReferenceEquals(failedPlayer, player)) return;
        Stop();
        Failed?.Invoke(error);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        Failed = null;
        Ended = null;
    }
}
