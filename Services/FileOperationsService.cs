using Microsoft.Extensions.Options;
using TestProject.Infrastructure;
using TestProject.Models;

namespace TestProject.Services {
    /// <summary>
    /// Write side: upload, new folder, rename, move, copy, delete.
    ///
    /// Rules that hold for every operation:
    ///   * all paths go through <see cref="PathResolver"/> (no escape from the home directory);
    ///   * the home directory itself can never be deleted, moved or renamed;
    ///   * name collisions never overwrite: the new item gets "name (1).ext", "name (2).ext", ...
    ///   * a folder cannot be moved or copied into itself;
    ///   * caches are updated right away so the next listing is already correct.
    /// </summary>
    public sealed class FileOperationsService {
        private readonly PathResolver _paths;
        private readonly DirectorySizeCache _sizes;
        private readonly FileIndex _index;
        private readonly FileSystemService _fs;
        private readonly FileBrowserOptions _options;

        public FileOperationsService(PathResolver paths, DirectorySizeCache sizes, FileIndex index,
            FileSystemService fs, IOptions<FileBrowserOptions> options) {
            _paths = paths;
            _sizes = sizes;
            _index = index;
            _fs = fs;
            _options = options.Value;
        }

        /// <summary>
        /// Streams one upload to disk. The data goes to a hidden temporary file first and is renamed
        /// into place only when complete, so a cancelled upload never leaves a half-written file
        /// under the real name.
        /// </summary>
        public async Task<EntryDto> SaveUploadAsync(string? folderVirtualPath, string? fileName, Stream content, CancellationToken ct) {
            var folder = _paths.ResolveExistingDirectory(folderVirtualPath);
            // Some browsers send a full client path ("C:\fakepath\x.txt"). Keep only the last part,
            // splitting on both separators: on macOS/Linux Path.GetFileName ignores '\'.
            var raw = fileName ?? "";
            var name = raw[(raw.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
            var target = UniqueTarget(_paths.ResolveChild(folder, name).FullPath);
            var temp = Path.Combine(folder.FullPath, $".upload-{Guid.NewGuid():N}.part");

            try {
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 bufferSize: 81920, useAsync: true)) {
                    var buffer = new byte[81920];
                    long written = 0;
                    int read;
                    while ((read = await content.ReadAsync(buffer, ct)) > 0) {
                        written += read;
                        if (written > _options.MaxUploadBytes) {
                            throw FileBrowserException.TooLarge($"Uploads are limited to {_options.MaxUploadBytes:N0} bytes.");
                        }
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                }
                // Another upload may have taken the name while this one streamed; pick again.
                target = UniqueTarget(target);
                File.Move(temp, target);
            }
            finally {
                if (File.Exists(temp)) File.Delete(temp);
            }

            Touched(target);
            return _fs.Describe(new FileInfo(target));
        }

        public EntryDto CreateFolder(string? parentVirtualPath, string? name) {
            var parent = _paths.ResolveExistingDirectory(parentVirtualPath);
            var target = _paths.ResolveChild(parent, name);
            if (Directory.Exists(target.FullPath) || File.Exists(target.FullPath)) {
                throw FileBrowserException.Conflict($"'{name}' already exists here.");
            }
            Directory.CreateDirectory(target.FullPath);
            Touched(target.FullPath);
            return _fs.Describe(new DirectoryInfo(target.FullPath));
        }

        public EntryDto Rename(string? virtualPath, string? newName) {
            var source = RequireNotRoot(_paths.ResolveExisting(virtualPath));
            var parent = _paths.Resolve(FileSystemService.VirtualParent(source.VirtualPath));
            var target = _paths.ResolveChild(parent, newName);
            if (target.FullPath == source.FullPath) return _fs.Describe(source.VirtualPath);

            // A case-only rename ("a.txt" -> "A.txt") on a case-insensitive disk "exists" already.
            var caseOnly = target.FullPath.Equals(source.FullPath, PathResolver.PathComparison);
            if (!caseOnly && (File.Exists(target.FullPath) || Directory.Exists(target.FullPath))) {
                throw FileBrowserException.Conflict($"'{newName}' already exists here.");
            }
            MoveOnDisk(source.FullPath, target.FullPath);
            Removed(source.FullPath);
            Touched(target.FullPath);
            return _fs.Describe(target.VirtualPath);
        }

        public IReadOnlyList<EntryDto> Move(TransferRequest request) =>
            Transfer(request, (src, dst) => {
                MoveOnDisk(src, dst);
                Removed(src);
            });

        public IReadOnlyList<EntryDto> Copy(TransferRequest request) =>
            Transfer(request, (src, dst) => {
                if (Directory.Exists(src)) CopyDirectory(src, dst);
                else File.Copy(src, dst);
            });

        public int Delete(DeleteRequest request) {
            var items = RequireSources(request.Paths).Select(p => RequireNotRoot(_paths.ResolveExisting(p))).ToList();
            foreach (var item in items) {
                if (Directory.Exists(item.FullPath)) Directory.Delete(item.FullPath, recursive: true);
                else if (File.Exists(item.FullPath)) File.Delete(item.FullPath); // may be gone if a parent was also listed
                Removed(item.FullPath);
            }
            return items.Count;
        }

        // ---------------------------------------------------------------- helpers

        private IReadOnlyList<EntryDto> Transfer(TransferRequest request, Action<string, string> apply) {
            var destination = _paths.ResolveExistingDirectory(request.Destination);
            var sources = RequireSources(request.Sources).Select(p => RequireNotRoot(_paths.ResolveExisting(p))).ToList();

            // Validate everything before touching the disk, so a bad item does not leave a half-done batch.
            foreach (var s in sources) {
                if (Directory.Exists(s.FullPath) && PathResolver.IsWithin(destination.FullPath, s.FullPath)) {
                    throw FileBrowserException.BadRequest($"Cannot put the folder '{s.Name}' inside itself.");
                }
            }

            var results = new List<EntryDto>();
            foreach (var s in sources) {
                var target = UniqueTarget(Path.Combine(destination.FullPath, s.Name));
                apply(s.FullPath, target);
                Touched(target);
                results.Add(_fs.Describe(Directory.Exists(target) ? new DirectoryInfo(target) : new FileInfo(target)));
            }
            return results;
        }

        private static void MoveOnDisk(string source, string target) {
            if (Directory.Exists(source)) Directory.Move(source, target);
            else File.Move(source, target);
        }

        /// <summary>Copies a tree without recursion in our own code. Links are recreated as links, not followed.</summary>
        private static void CopyDirectory(string source, string target) {
            var pending = new Stack<(DirectoryInfo From, string To)>();
            pending.Push((new DirectoryInfo(source), target));
            while (pending.Count > 0) {
                var (from, to) = pending.Pop();
                Directory.CreateDirectory(to);
                foreach (var info in from.EnumerateFileSystemInfos()) {
                    var dest = Path.Combine(to, info.Name);
                    if (info.LinkTarget != null) {
                        if (info is DirectoryInfo) Directory.CreateSymbolicLink(dest, info.LinkTarget);
                        else File.CreateSymbolicLink(dest, info.LinkTarget);
                    }
                    else if (info is DirectoryInfo sub) {
                        pending.Push((sub, dest));
                    }
                    else {
                        ((FileInfo)info).CopyTo(dest);
                    }
                }
            }
        }

        /// <summary>"report.pdf" -> "report (1).pdf" -> "report (2).pdf" ... until the name is free.</summary>
        internal static string UniqueTarget(string fullPath) {
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath)) return fullPath;
            var dir = Path.GetDirectoryName(fullPath)!;
            var isDir = Directory.Exists(fullPath);
            var stem = isDir ? Path.GetFileName(fullPath) : Path.GetFileNameWithoutExtension(fullPath);
            var ext = isDir ? "" : Path.GetExtension(fullPath);
            for (var i = 1; ; i++) {
                var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
        }

        private static IReadOnlyList<string> RequireSources(IReadOnlyList<string>? paths) {
            if (paths == null || paths.Count == 0) throw FileBrowserException.BadRequest("Select at least one item.");
            return paths.Distinct().ToList();
        }

        private static ResolvedPath RequireNotRoot(ResolvedPath p) {
            if (p.IsRoot) throw FileBrowserException.Forbidden("The home directory itself cannot be changed.");
            return p;
        }

        private void Touched(string fullPath) {
            _sizes.Invalidate(fullPath);
            if (_options.EnableSearchIndex && _index.IsReady) _index.Upsert(fullPath);
        }

        private void Removed(string fullPath) {
            _sizes.InvalidateTree(fullPath);
            if (_options.EnableSearchIndex) _index.Remove(fullPath);
        }
    }
}
