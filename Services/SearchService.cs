using System.Diagnostics;
using Microsoft.Extensions.Options;
using TestProject.Infrastructure;
using TestProject.Models;

namespace TestProject.Services {
    /// <summary>
    /// Finds entries under a folder. Uses the in-memory <see cref="FileIndex"/> when it is ready and
    /// walks the disk otherwise; both paths share the same matching and ranking code.
    /// Only the best <c>limit</c> hits are kept (a bounded priority queue), so memory stays small
    /// even when a query like "*" matches every file.
    /// </summary>
    public sealed class SearchService {
        private readonly PathResolver _paths;
        private readonly FileIndex _index;
        private readonly FileSystemService _fs;
        private readonly FileBrowserOptions _options;

        public SearchService(PathResolver paths, FileIndex index, FileSystemService fs, IOptions<FileBrowserOptions> options) {
            _paths = paths;
            _index = index;
            _fs = fs;
            _options = options.Value;
        }

        public async Task<SearchResponse> SearchAsync(string? scope, string? text, int? limit, CancellationToken ct) {
            var sw = Stopwatch.StartNew();
            var dir = _paths.ResolveExistingDirectory(scope);
            var query = SearchQuery.Parse(text);
            var max = Math.Clamp(limit ?? _options.MaxSearchResults, 1, _options.MaxSearchResults);

            var useIndex = _options.EnableSearchIndex && _index.IsReady;
            var candidates = useIndex ? _index.EntriesUnder(dir.FullPath, ct) : WalkDisk(dir.FullPath, ct);

            // Keep the best `max` hits. PriorityQueue pops the smallest priority, so store the
            // inverse order: the worst kept hit sits on top and is the one evicted.
            var best = new PriorityQueue<FileIndex.Entry, (int Rank, int Depth, string Path)>(
                Comparer<(int Rank, int Depth, string Path)>.Create((a, b) => Order(b, a)));
            var total = 0;
            foreach (var e in candidates) {
                if (FileSystemService.IsUploadTemp(e.Name)) continue;
                if (!query.Matches(e.Name, e.IsDirectory, e.Size, e.ModifiedUtc)) continue;
                total++;
                var key = (query.Rank(e.Name), Depth(e.FullPath), e.FullPath);
                if (best.Count < max) {
                    best.Enqueue(e, key);
                }
                else if (best.TryPeek(out _, out var worst) && Order(key, worst) < 0) {
                    best.DequeueEnqueue(e, key);
                }
            }

            var ordered = new List<(FileIndex.Entry Entry, (int, int, string) Key)>(best.Count);
            while (best.TryDequeue(out var e, out var k)) ordered.Add((e, k));
            ordered.Reverse(); // the queue gave worst-first

            var results = new EntryDto[ordered.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, ordered.Count),
                new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
                (i, _) => {
                    results[i] = _fs.Describe(ordered[i].Entry);
                    return ValueTask.CompletedTask;
                });

            return new SearchResponse(dir.VirtualPath, query.Text, results, ViewSummary.From(results),
                Truncated: total > results.Length, FromIndex: useIndex, ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 1));
        }

        private static int Order((int Rank, int Depth, string Path) a, (int Rank, int Depth, string Path) b) {
            var c = a.Rank.CompareTo(b.Rank);
            if (c != 0) return c;
            c = a.Depth.CompareTo(b.Depth);
            return c != 0 ? c : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        }

        private static int Depth(string path) {
            var n = 0;
            foreach (var ch in path) if (ch == Path.DirectorySeparatorChar) n++;
            return n;
        }

        private static IEnumerable<FileIndex.Entry> WalkDisk(string folder, CancellationToken ct) {
            var n = 0;
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", FileIndex.WalkOptions)) {
                if ((++n & 0xFF) == 0) ct.ThrowIfCancellationRequested();
                yield return FileIndex.ToEntry(info);
            }
        }
    }
}
