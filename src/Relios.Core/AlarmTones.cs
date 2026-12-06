namespace Relios.Core;

public sealed record AlarmTone(string Id, string Name, string Description);

/// <summary>Stable identifiers for the alarm sounds bundled with the application.</summary>
public static class AlarmTones
{
    public const string DefaultId = "gentle-tone";

    public static IReadOnlyList<AlarmTone> All { get; } = Array.AsReadOnly(new[]
    {
        new AlarmTone(DefaultId, "Yumuşak Tını", "Yavaşça yükselen ve sönen sakin bir ton."),
        new AlarmTone("warm-keys", "Sıcak Tuşlar", "Sakin ve sıcak klavye notaları."),
        new AlarmTone("wooden-chime", "Ahşap Tını", "Kısa, tok ve ahşabı andıran bir tını."),
        new AlarmTone("calm-melody", "Sakin Melodi", "Yavaş ilerleyen kısa bir melodi."),
        new AlarmTone("gentle-harp", "Hafif Arp", "Hafifçe yükselen yumuşak tel sesleri."),
        new AlarmTone("round-tone", "Yuvarlak Ton", "Sade ve yuvarlak bir hatırlatma tonu."),
        new AlarmTone("soft-knock", "Nazik Vuruş", "Hafif ve kısa vuruşlardan oluşan bir uyarı."),
        new AlarmTone("morning-light", "Gün Işığı", "Aydınlık, kısa bir nota dizisi."),
        new AlarmTone("warm-chord", "Sıcak Akor", "Birlikte sönen uyumlu ve sıcak notalar."),
        new AlarmTone("two-notes", "İki Nota", "Ardışık iki yumuşak nota.")
    });

    private static readonly HashSet<string> KnownIds = new(All.Select(tone => tone.Id), StringComparer.Ordinal);

    public static bool IsKnown(string? id) => id is not null && KnownIds.Contains(id);

    public static string ResolveId(string? id) => IsKnown(id) ? id! : DefaultId;
}
