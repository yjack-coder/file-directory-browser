using Microsoft.Extensions.Options;
using TestProject.Infrastructure;

namespace TestProject.Services {
    /// <summary>
    /// Keeps the caches honest when files change behind the app's back (Finder, a script, another user).
    /// Changes made through the API are applied to the caches directly by <see cref="FileOperationsService"/>,
    /// because OS notifications arrive with a delay (FSEvents on macOS batches them) and the user
    /// should see their own change at once. Doing both is safe: every update is idempotent.
    /// </summary>
    public sealed class FileSystemWatcherService : IHostedService, IDisposable {
        private readonly PathResolver _paths;
        private readonly DirectorySizeCache _sizes;
        private readonly FileIndex _index;
        private readonly FileBrowserOptions _options;
        private readonly ILogger<FileSystemWatcherService> _logger;
        private readonly CancellationTokenSource _stopping = new();
        private FileSystemWatcher? _watcher;

        public FileSystemWatcherService(PathResolver paths, DirectorySizeCache sizes, FileIndex index,
            IOptions<FileBrowserOptions> options, ILogger<FileSystemWatcherService> logger) {
            _paths = paths;
            _sizes = sizes;
            _index = index;
            _options = options.Value;
            _logger = logger;
        }

        public Task StartAsync(CancellationToken cancellationToken) {
            _watcher = new FileSystemWatcher(_paths.RootPath) {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                               NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024, // the maximum; fewer overflows during bulk copies
            };
            _watcher.Created += (_, e) => OnChanged(e.FullPath);
            _watcher.Changed += (_, e) => OnChanged(e.FullPath);
            _watcher.Deleted += (_, e) => OnDeleted(e.FullPath);
            _watcher.Renamed += (_, e) => { OnDeleted(e.OldFullPath); OnChanged(e.FullPath); };
            _watcher.Error += (_, e) => OnOverflow(e.GetException());
            _watcher.EnableRaisingEvents = true;

            if (_options.EnableSearchIndex) {
                // Do not block startup on a large tree; search falls back to disk until this is done.
                _ = Task.Run(() => RebuildSafelyAsync(_stopping.Token));
            }
            _logger.LogInformation("Serving {Root}", _paths.RootPath);
            return Task.CompletedTask;
        }

        private void OnChanged(string fullPath) {
            _sizes.Invalidate(fullPath);
            if (_options.EnableSearchIndex) _index.Upsert(fullPath);
        }

        private void OnDeleted(string fullPath) {
            _sizes.InvalidateTree(fullPath);
            if (_options.EnableSearchIndex) _index.Remove(fullPath);
        }

        /// <summary>The OS dropped events, so nothing cached can be trusted: start over.</summary>
        private void OnOverflow(Exception ex) {
            _logger.LogWarning(ex, "File watcher lost events; clearing caches and rebuilding the index");
            _sizes.Clear();
            if (_options.EnableSearchIndex) _ = Task.Run(() => RebuildSafelyAsync(_stopping.Token));
        }

        private async Task RebuildSafelyAsync(CancellationToken ct) {
            try {
                await _index.RebuildAsync(ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) {
                _logger.LogError(ex, "Building the search index failed; search will walk the disk");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) {
            _stopping.Cancel();
            if (_watcher != null) _watcher.EnableRaisingEvents = false;
            return Task.CompletedTask;
        }

        public void Dispose() {
            _watcher?.Dispose();
            _stopping.Dispose();
        }
    }
}
