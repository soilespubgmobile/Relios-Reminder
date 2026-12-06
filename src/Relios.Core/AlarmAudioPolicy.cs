using System.Globalization;

namespace Relios.Core;

/// <summary>Audio decisions independent of the clock, player, operating system, and database.</summary>
public static class AlarmAudioPolicy
{
    public const int DefaultVolume = 40;

    public static int ResolveVolume(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int volume)
            ? Math.Clamp(volume, 0, 100)
            : DefaultVolume;

    public static double PlaybackVolume(Func<string, string, string> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return ResolveVolume(setting("volume", DefaultVolume.ToString(CultureInfo.InvariantCulture))) / 100d;
    }

    /// <summary>Start is included, end is excluded; equal boundaries mean the entire day.</summary>
    public static bool IsQuietTime(TimeOnly localTime, TimeOnly start, TimeOnly end) =>
        start == end || (start < end ? localTime >= start && localTime < end : localTime >= start || localTime < end);

    /// <param name="audibleCritical">Whether at least one critical reminder has its own sound enabled.</param>
    /// <param name="muted">The current alarm window's explicit mute state.</param>
    public static bool SoundAllowed(Func<string, string, string> setting, TimeOnly localTime, bool audibleCritical, bool muted = false)
    {
        ArgumentNullException.ThrowIfNull(setting);
        // Quiet-hour overrides never override an explicit mute or a zero volume.
        if (muted || setting("sound_enabled", "1") != "1" || PlaybackVolume(setting) == 0) return false;
        if (setting("quiet_enabled", "0") != "1") return true;

        var start = ResolveTime(setting("quiet_start", "22:00"), new TimeOnly(22, 0));
        var end = ResolveTime(setting("quiet_end", "08:00"), new TimeOnly(8, 0));
        return !IsQuietTime(localTime, start, end) || (audibleCritical && setting("critical_override", "0") == "1");
    }

    private static TimeOnly ResolveTime(string? value, TimeOnly fallback) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : fallback;
}
