using System.Collections.Concurrent;
using System.Diagnostics;

namespace TestProject.Services {
    /// <summary>
    /// An in-memory copy of the file tree's metadata (name, size, date; no contents), so a search is
    /// a scan over memory instead of a walk over the disk. It is built once in the background at
    /// startup and then kept current by <see cref="FileSystemWatcherService"/> and by the app's own
    /// file operations. Until the first build finishes, <see cref="IsReady"/> is false and
    /// <see cref="SearchService"/> falls back to walking the disk, so search works from the first second.
    /// </summary>
    public sealed class FileIndex {
        public sealed record Entry(string FullPath, string Name, bool IsDirectory, long Size, DateTime ModifiedUtc);

        private readonly PathResolver _paths;
        private readonly ILogger<FileIndex> _logger;
        private readonly ConcurrentDictionary<string, Entry> _entries;
        private readonly SemaphoreSlim _rebuildLock = new(1, 1);
        private volatile bool _ready;

        internal static readonly EnumerationOptions WalkOptions = new() {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        public FileIndex(PathResolver paths, ILogger<FileIndex> logger) {
            _paths = paths;
            _logger = logger;
            _entries = new ConcurrentDictionary<string, Entry>(
                OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        }

        public bool IsReady => _ready;
        public int Count => _entries.Count;

        public async Task RebuildAsync(CancellationToken ct) {
            await _rebuildLock.WaitAsync(ct);
            try {
                _ready = false;
                var sw = Stopwatch.StartNew();
                _entries.Clear();
                await Task.Run(() => AddTree(_paths.RootPath, ct), ct);
                _ready = true;
                _logger.LogInformation("Search index built: {Count:N0} entries in {Ms:N0} ms", _entries.Count, sw.ElapsedMilliseconds);
            }
            finally {
                _rebuildLock.Release();
            }
        }

        /// <summary>Adds or refreshes one path; if it is a folder that just appeared, its whole subtree is added.</summary>
        public void Upsert(string fullPath) {
            FileSystemInfo info = Directory.Exists(fullPath) ? new DirectoryInfo(fullPath) : new FileInfo(fullPath);
            if (!info.Exists) {
                Remove(fullPath);
                return;
            }
            var isDir = info is DirectoryInfo;
            var isNew = _entries.TryAdd(fullPath, ToEntry(info));
            if (!isNew) _entries[fullPath] = ToEntry(info);
            if (isDir && isNew && info.LinkTarget == null) AddTree(fullPath, CancellationToken.None);
        }

        /// <summary>Removes a path and, if it was a folder, everything below it.</summary>
        public void Remove(string fullPath) {
            if (_entries.TryRemove(fullPath, out var removed) && !removed.IsDirectory) return;
            var prefix = Path.TrimEndingDirectorySeparator(fullPath) + Path.DirectorySeparatorChar;
            foreach (var key in _entries.Keys) {
                if (key.StartsWith(prefix, PathResolver.PathComparison)) _entries.TryRemove(key, out _);
            }
        }

        /// <summary>
        /// Linear scan with early filtering by folder. A scan over memory is fast enough at the sizes
        /// measured in the README, and far simpler to keep current than a trie or an inverted index.
        /// </summary>
        public IEnumerable<Entry> EntriesUnder(string scopeFullPath, CancellationToken ct) {
            var prefix = Path.TrimEndingDirectorySeparator(scopeFullPath) + Path.DirectorySeparatorChar;
            var n = 0;
            foreach (var entry in _entries.Values) {
                if ((++n & 0xFFF) == 0) ct.ThrowIfCancellationRequested(); // check every 4096 entries
                if (entry.FullPath.StartsWith(prefix, PathResolver.PathComparison)) yield return entry;
            }
        }

        private void AddTree(string folder, CancellationToken ct) {
            var n = 0;
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", WalkOptions)) {
                if ((++n & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
                _entries[info.FullName] = ToEntry(info);
            }
        }

        internal static Entry ToEntry(FileSystemInfo info) => new(
            info.FullName,
            info.Name,
            info is DirectoryInfo,
            info is FileInfo f ? f.Length : 0,
            info.LastWriteTimeUtc);
    }
}
