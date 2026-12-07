using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TestProject.Infrastructure;
using TestProject.Services;

namespace TestProject.Tests;

/// <summary>A throwaway home directory with the full service graph wired the same way Program.cs does.</summary>
public sealed class TempHome : IDisposable {
    public string Root { get; }
    public string Outside { get; }
    public FileBrowserOptions Options { get; } = new() { MaxUploadBytes = 1024, MaxSearchResults = 50 };
    public PathResolver Paths { get; }
    public DirectorySizeCache Sizes { get; } = new();
    public FileIndex Index { get; }
    public FileSystemService Fs { get; }
    public SearchService Search { get; }
    public FileOperationsService Ops { get; }

    public TempHome() {
        var baseDir = Path.Combine(Path.GetTempPath(), "fb-tests-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(baseDir, "home");
        Outside = Path.Combine(baseDir, "outside");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Outside);
        File.WriteAllText(Path.Combine(Outside, "secret.txt"), "do not serve");

        var options = Microsoft.Extensions.Options.Options.Create(Options);
        Paths = new PathResolver(Root);
        Index = new FileIndex(Paths, NullLogger<FileIndex>.Instance);
        Fs = new FileSystemService(Paths, Sizes);
        Search = new SearchService(Paths, Index, Fs, options);
        Ops = new FileOperationsService(Paths, Sizes, Index, Fs, options);
    }

    public string Write(string virtualPath, string content = "") {
        var full = Path.Combine(Root, virtualPath.TrimStart('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose() {
        try { Directory.Delete(Path.GetDirectoryName(Root)!, recursive: true); } catch { /* best effort */ }
    }
}
