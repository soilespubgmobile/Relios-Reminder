using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Relios.Core;

namespace Relios.App;

internal static class AlarmSound
{
    private static readonly object Gate = new();
    // Only the built-in catalog can create a resource entry. The ten payloads
    // are loaded independently on first use; arbitrary IDs never grow a cache.
    private static readonly IReadOnlyDictionary<string, Lazy<SoundData>> Sounds =
        AlarmTones.All.ToDictionary(tone => tone.Id,
            tone => new Lazy<SoundData>(() => ReadResource(tone.Id)), StringComparer.Ordinal);

    // MediaPlayer needs a local URI. Keep the WAV inside the executable and
    // materialize it only when requested, in the application's own data folder.
    // No assembly location or loose file beside the executable is required.
    internal static string EnsureAvailable(string dataFolder, string? toneId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        string cache = Path.Combine(Path.GetFullPath(dataFolder), "Cache");
        SoundData sound = Sounds[AlarmTones.ResolveId(toneId)].Value;
        string destination = Path.Combine(cache, sound.FileName);
        lock (Gate)
        {
            Directory.CreateDirectory(cache);
            if (MatchesResource(destination, sound)) return destination;

            string temporary = Path.Combine(cache, $".alarm-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    output.Write(sound.Bytes);
                    output.Flush(true);
                }
                // Same-directory replacement keeps a partial write from ever
                // becoming the playable resource after interruption.
                File.Move(temporary, destination, true);
                return destination;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static bool MatchesResource(string path, SoundData sound)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return input.Length == sound.Bytes.Length &&
                SHA256.HashData(input).AsSpan().SequenceEqual(sound.Hash);
        }
        catch (IOException) { return false; }
    }

    private static SoundData ReadResource(string toneId)
    {
        string resourceName = $"Relios.App.Sounds.{toneId}.wav";
        using Stream input = typeof(AlarmSound).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("Programın gömülü alarm sesi bulunamadı.");
        using var output = new MemoryStream();
        input.CopyTo(output);
        byte[] bytes = output.ToArray();
        byte[] hash = SHA256.HashData(bytes);
        return new SoundData(bytes, hash, $"alarm-{toneId}-{Convert.ToHexString(hash).ToLowerInvariant()}.wav");
    }

    private sealed record SoundData(byte[] Bytes, byte[] Hash, string FileName);
}
