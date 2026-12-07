using System.Text;
using TestProject.Infrastructure;
using TestProject.Models;
using TestProject.Services;

namespace TestProject.Tests;

public class ServiceTests : IDisposable {
    private readonly TempHome _home = new();
    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task Listing_reports_counts_and_recursive_folder_sizes() {
        _home.Write("/a.txt", "12345");
        _home.Write("/docs/b.txt", "1234567890");
        _home.Write("/docs/deep/c.txt", "123");

        var listing = await _home.Fs.ListAsync("/", default);

        Assert.Equal(1, listing.Summary.FileCount);
        Assert.Equal(1, listing.Summary.FolderCount);
        Assert.Equal(18, listing.Summary.TotalBytes);
        var docs = listing.Entries.Single(e => e.IsDirectory);
        Assert.Equal(13, docs.Size);
        Assert.Equal(2, docs.ItemCount);
    }

    [Fact]
    public async Task Size_cache_updates_only_after_invalidation() {
        var file = _home.Write("/docs/deep/c.txt", "123");
        Assert.Equal(3, (await _home.Fs.ListAsync("/", default)).Summary.TotalBytes);

        File.AppendAllText(file, "4567");
        Assert.Equal(3, (await _home.Fs.ListAsync("/", default)).Summary.TotalBytes); // still cached

        _home.Sizes.Invalidate(file);
        Assert.Equal(7, (await _home.Fs.ListAsync("/", default)).Summary.TotalBytes);
    }

    [Fact]
    public async Task Index_and_disk_search_return_the_same_results() {
        for (var i = 0; i < 30; i++) _home.Write($"/d{i % 3}/file{i}.csv", "x");
        _home.Write("/d0/notes.txt");

        var fromDisk = await _home.Search.SearchAsync("/", "*.csv", null, default);
        await _home.Index.RebuildAsync(default);
        var fromIndex = await _home.Search.SearchAsync("/", "*.csv", null, default);

        Assert.False(fromDisk.FromIndex);
        Assert.True(fromIndex.FromIndex);
        Assert.Equal(30, fromIndex.Results.Count);
        Assert.Equal(fromDisk.Results.Select(r => r.Path), fromIndex.Results.Select(r => r.Path));
    }

    [Fact]
    public async Task Search_keeps_only_the_best_hits_and_reports_truncation() {
        _home.Write("/report");
        for (var i = 0; i < 80; i++) _home.Write($"/x/old-report-{i}.txt");

        var result = await _home.Search.SearchAsync("/", "report", 10, default);

        Assert.Equal(10, result.Results.Count);
        Assert.True(result.Truncated);
        Assert.Equal("/report", result.Results[0].Path); // exact name ranks first
    }

    [Fact]
    public async Task Search_is_scoped_to_the_folder() {
        _home.Write("/a/match.txt");
        _home.Write("/b/match.txt");
        var result = await _home.Search.SearchAsync("/a", "match", null, default);
        Assert.Equal(new[] { "/a/match.txt" }, result.Results.Select(r => r.Path));
    }

    [Fact]
    public async Task Upload_never_overwrites() {
        _home.Write("/up/a.txt", "old");
        var saved = await _home.Ops.SaveUploadAsync("/up", "a.txt", new MemoryStream("new"u8.ToArray()), default);

        Assert.Equal("a (1).txt", saved.Name);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_home.Root, "up/a.txt")));
    }

    [Fact]
    public async Task Upload_strips_client_paths_from_the_name() {
        var saved = await _home.Ops.SaveUploadAsync("/", "C:\\fakepath\\..\\evil.txt", new MemoryStream("x"u8.ToArray()), default);
        Assert.Equal("/evil.txt", saved.Path);
    }

    [Fact]
    public async Task Upload_over_the_limit_is_rejected_and_leaves_nothing_behind() {
        var tooBig = new MemoryStream(new byte[_home.Options.MaxUploadBytes + 1]);
        var ex = await Assert.ThrowsAsync<FileBrowserException>(() => _home.Ops.SaveUploadAsync("/", "big.bin", tooBig, default));

        Assert.Equal(413, ex.StatusCode);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_home.Root));
    }

    [Fact]
    public void Folder_cannot_be_moved_into_itself() {
        _home.Write("/a/b/file.txt");
        var ex = Assert.Throws<FileBrowserException>(() => _home.Ops.Move(new TransferRequest(new[] { "/a" }, "/a/b")));
        Assert.Equal(400, ex.StatusCode);
        Assert.True(File.Exists(Path.Combine(_home.Root, "a/b/file.txt")));
    }

    [Fact]
    public void Copy_duplicates_a_tree_and_renames_on_collision() {
        _home.Write("/src/x/1.txt", "1");
        _home.Write("/src/2.txt", "2");
        _home.Write("/dst/src/keep.txt");

        var copied = _home.Ops.Copy(new TransferRequest(new[] { "/src" }, "/dst"));

        Assert.Equal("/dst/src (1)", copied.Single().Path);
        Assert.Equal("1", File.ReadAllText(Path.Combine(_home.Root, "dst/src (1)/x/1.txt")));
        Assert.True(File.Exists(Path.Combine(_home.Root, "src/2.txt"))); // source untouched
    }

    [Fact]
    public void Home_directory_itself_cannot_be_deleted_or_renamed() {
        Assert.Equal(403, Assert.Throws<FileBrowserException>(() => _home.Ops.Delete(new DeleteRequest(new[] { "/" }))).StatusCode);
        Assert.Equal(403, Assert.Throws<FileBrowserException>(() => _home.Ops.Rename("/", "x")).StatusCode);
    }

    [Fact]
    public void Rename_allows_a_case_only_change() {
        _home.Write("/readme.md");
        var renamed = _home.Ops.Rename("/readme.md", "README.md");
        Assert.Equal("README.md", renamed.Name);
    }

    [Fact]
    public void Unique_target_counts_up() {
        _home.Write("/r.pdf");
        _home.Write("/r (1).pdf");
        Assert.EndsWith("r (2).pdf", FileOperationsService.UniqueTarget(Path.Combine(_home.Root, "r.pdf")));
    }
}
