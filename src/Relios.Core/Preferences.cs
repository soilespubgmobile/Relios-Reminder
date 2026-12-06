using System.Collections.ObjectModel;
using System.Globalization;

namespace Relios.Core;

public static class Preferences
{
    public static IReadOnlyDictionary<string,string> Defaults { get; } = new ReadOnlyDictionary<string,string>(new Dictionary<string,string>(StringComparer.Ordinal)
    {
        ["theme"]="Graphite", ["sound_enabled"]="1", ["volume"]=AlarmAudioPolicy.DefaultVolume.ToString(CultureInfo.InvariantCulture), ["sound_repeat"]="0",
        ["alarm_sound"]=AlarmTones.DefaultId,
        ["topmost"]="1", ["quiet_enabled"]="0", ["quiet_start"]="22:00", ["quiet_end"]="08:00",
        ["critical_override"]="0", ["auto_backup"]="1"
    });

    public static bool IsValid(string key,string? value)
    {
        if(string.IsNullOrWhiteSpace(key) || key.Length>80 || value is null || value.Length>4000)return false;
        return key switch
        {
            "theme" => value is "Graphite" or "Soft Slate" or "Midnight" or "Warm Paper" or "Sistem",
            "alarm_sound" => AlarmTones.IsKnown(value),
            "volume" => Number(value,0,100),
            "sound_repeat" => Number(value,0,240),
            "quiet_start" or "quiet_end" => TimeOnly.TryParseExact(value,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _),
            "sound_enabled" or "topmost" or "quiet_enabled" or "critical_override" or "auto_backup" => value is "0" or "1",
            _ => true
        };
    }

    private static bool Number(string value,int min,int max) => int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var number) && number>=min && number<=max;

    public static void Validate(string key,string value)
    {
        if(!IsValid(key,value))throw new ArgumentException("Ayar değeri geçersiz: "+key);
    }
}
