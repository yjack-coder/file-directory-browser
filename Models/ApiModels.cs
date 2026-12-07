namespace TestProject.Models {
    /// <summary>One file or folder as the client sees it. Paths are virtual ("/docs/a.txt").</summary>
    public sealed record EntryDto(
        string Name,
        string Path,
        bool IsDirectory,
        long? Size,            // folders: total size of everything inside; null if it could not be read
        DateTime Modified,     // UTC
        string? Extension,
        int? ItemCount);       // folders only: direct children

    /// <summary>Totals for whatever the user is looking at (a folder or a page of search hits).</summary>
    public sealed record ViewSummary(int FileCount, int FolderCount, long TotalBytes) {
        public static ViewSummary From(IReadOnlyCollection<EntryDto> entries) => new(
            entries.Count(e => !e.IsDirectory),
            entries.Count(e => e.IsDirectory),
            entries.Sum(e => e.Size ?? 0));
    }

    public sealed record DirectoryListing(
        string Path,
        string? Parent,
        IReadOnlyList<EntryDto> Entries,
        ViewSummary Summary);

    public sealed record SearchResponse(
        string Scope,
        string Query,
        IReadOnlyList<EntryDto> Results,
        ViewSummary Summary,
        bool Truncated,        // more hits exist than were returned
        bool FromIndex,        // answered from the in-memory index (vs. walking the disk)
        double ElapsedMs);

    public sealed record UploadResult(IReadOnlyList<EntryDto> Saved);

    public sealed record CreateFolderRequest(string? Path, string? Name);

    public sealed record RenameRequest(string? Path, string? NewName);

    /// <summary>Move or copy several items into one destination folder.</summary>
    public sealed record TransferRequest(IReadOnlyList<string>? Sources, string? Destination);

    public sealed record TransferResult(IReadOnlyList<EntryDto> Items);

    public sealed record DeleteRequest(IReadOnlyList<string>? Paths);
}
