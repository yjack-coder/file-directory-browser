using TestProject.Infrastructure;
using TestProject.Services;

namespace TestProject.Tests;

public class PathResolverTests : IDisposable {
    private readonly TempHome _home = new();
    public void Dispose() => _home.Dispose();

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    [InlineData("docs", "/docs")]
    [InlineData("//docs///a.txt/", "/docs/a.txt")]
    [InlineData("\\docs\\a.txt", "/docs/a.txt")]
    public void Normalize_produces_canonical_virtual_paths(string? input, string expected) =>
        Assert.Equal(expected, PathResolver.Normalize(input));

    [Theory]
    [InlineData("/../etc")]
    [InlineData("/docs/../../etc/passwd")]
    [InlineData("..\\outside")]
    [InlineData("/./a")]
    public void Dot_segments_are_rejected(string input) {
        var ex = Assert.Throws<FileBrowserException>(() => _home.Paths.Resolve(input));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public void Symlink_pointing_outside_home_is_forbidden() {
        Directory.CreateSymbolicLink(Path.Combine(_home.Root, "escape"), _home.Outside);

        var ex = Assert.Throws<FileBrowserException>(() => _home.Paths.Resolve("/escape/secret.txt"));
        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public void Symlink_inside_home_is_allowed() {
        _home.Write("/real/a.txt", "a");
        Directory.CreateSymbolicLink(Path.Combine(_home.Root, "alias"), Path.Combine(_home.Root, "real"));

        var resolved = _home.Paths.Resolve("/alias/a.txt");
        Assert.Equal("/alias/a.txt", resolved.VirtualPath);
    }

    [Fact]
    public void ToVirtual_round_trips() {
        var full = _home.Write("/a/b/c.txt");
        Assert.Equal("/a/b/c.txt", _home.Paths.ToVirtual(full));
        Assert.Equal("/", _home.Paths.ToVirtual(_home.Root));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData(" padded ")]
    [InlineData("")]
    public void Invalid_names_are_rejected(string name) =>
        Assert.Throws<FileBrowserException>(() => PathResolver.ValidateName(name));

    [Fact]
    public void Missing_path_is_404() {
        var ex = Assert.Throws<FileBrowserException>(() => _home.Paths.ResolveExisting("/nope"));
        Assert.Equal(404, ex.StatusCode);
    }
}
