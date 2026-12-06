namespace Relios.Core;

public enum NoteView { Active, Archived, Trash }

/// <summary>A plain-text note. Revision prevents a stale editor from overwriting a newer save.</summary>
public sealed record Note
{
    public const int MaxTitleLength = 200;
    public const int MaxContentLength = 100_000;
    public long Id { get; init; }
    public string Title { get; init; } = "Adsız not";
    public string Content { get; init; } = "";
    public bool Pinned { get; init; }
    public bool Archived { get; init; }
    public bool Deleted { get; init; }
    public long Revision { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record NoteSummary(long Id, string Title, string Preview, bool Pinned,
    bool Archived, bool Deleted, DateTimeOffset UpdatedAt, long Revision);

public sealed record NoteSearchResult(IReadOnlyList<NoteSummary> Items, int Total);
