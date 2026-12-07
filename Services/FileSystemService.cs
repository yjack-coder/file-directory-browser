using TestProject.Models;

namespace TestProject.Services {
    /// <summary>Read side: list a folder, describe one entry.</summary>
    public sealed class FileSystemService {
        private readonly PathResolver _paths;
        private readonly DirectorySizeCache _sizes;

        private static readonly EnumerationOptions DirectChildren = new() { IgnoreInaccessible = true };

        public FileSystemService(PathResolver paths, DirectorySizeCache sizes) {
            _paths = paths;
            _sizes = sizes;
        }

        public async Task<DirectoryListing> ListAsync(string? virtualPath, CancellationToken ct) {
            var dir = _paths.ResolveExistingDirectory(virtualPath);
            var children = new DirectoryInfo(dir.FullPath).EnumerateFileSystemInfos("*", DirectChildren)
                .Where(i => !IsUploadTemp(i.Name))
                .ToList();

            // Folder sizes need a walk of each subtree. Run them in parallel (disk walks are mostly
            // waiting on I/O), bounded so a folder with 5,000 subfolders does not flood the thread pool.
            var entries = new EntryDto[children.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, children.Count),
                new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
                (i, _) => {
                    entries[i] = Describe(children[i]);
                    return ValueTask.CompletedTask;
                });

            var parent = dir.IsRoot ? null : VirtualParent(dir.VirtualPath);
            return new DirectoryListing(dir.VirtualPath, parent, entries, ViewSummary.From(entries));
        }

        public EntryDto Describe(string virtualPath) {
            var p = _paths.ResolveExisting(virtualPath);
            return Describe(Directory.Exists(p.FullPath) ? new DirectoryInfo(p.FullPath) : new FileInfo(p.FullPath));
        }

        public EntryDto Describe(FileSystemInfo info) {
            var virtualPath = _paths.ToVirtual(info.FullName);
            if (info is FileInfo file) {
                return new EntryDto(file.Name, virtualPath, false, file.Length, file.LastWriteTimeUtc,
                    NormalizeExtension(file.Extension), null);
            }
            long? size = null;
            int? count = null;
            // A link to a folder is listed but not walked: its target may be huge or outside the home.
            if (info.LinkTarget == null) {
                try {
                    var stats = _sizes.Get(info.FullName);
                    size = stats.Bytes;
                    count = stats.ItemCount;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) {
                    // Leave size unknown rather than failing the whole listing.
                }
            }
            return new EntryDto(info.Name, virtualPath, true, size, info.LastWriteTimeUtc, null, count);
        }

        /// <summary>Same as <see cref="Describe(FileSystemInfo)"/> but from index data, with no disk access for files.</summary>
        public EntryDto Describe(FileIndex.Entry e) => e.IsDirectory
            ? Describe(new DirectoryInfo(e.FullPath))
            : new EntryDto(e.Name, _paths.ToVirtual(e.FullPath), false, e.Size, e.ModifiedUtc,
                NormalizeExtension(Path.GetExtension(e.Name)), null);

        /// <summary>In-progress uploads (see <see cref="FileOperationsService.SaveUploadAsync"/>) are not shown.</summary>
        public static bool IsUploadTemp(string name) =>
            name.StartsWith(".upload-", StringComparison.Ordinal) && name.EndsWith(".part", StringComparison.Ordinal);

        public static string VirtualParent(string virtualPath) {
            var slash = virtualPath.LastIndexOf('/');
            return slash <= 0 ? "/" : virtualPath[..slash];
        }

        private static string? NormalizeExtension(string ext) =>
            ext.Length > 1 ? ext[1..].ToLowerInvariant() : null;
    }
}
