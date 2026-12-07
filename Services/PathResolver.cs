using Microsoft.Extensions.Options;
using TestProject.Infrastructure;

namespace TestProject.Services {
    /// <summary>A path the client sent ("/docs/a.txt") paired with its location on disk.</summary>
    public readonly record struct ResolvedPath(string VirtualPath, string FullPath) {
        public bool IsRoot => VirtualPath == "/";
        public string Name => IsRoot ? "" : System.IO.Path.GetFileName(FullPath);
    }

    /// <summary>
    /// The security boundary of the application. Every path that comes from a request goes
    /// through here, and nothing outside the configured home directory can be reached:
    /// ".." segments are rejected, and symbolic links that point outside the home are refused.
    ///
    /// Clients only ever see "virtual" paths that start at "/" (the home directory) and use
    /// forward slashes on every OS, so no server path ever leaks into the UI or the URL.
    /// </summary>
    public sealed class PathResolver {
        private static readonly char[] Separators = { '/', '\\' };
        private static readonly char[] InvalidNameChars =
            System.IO.Path.GetInvalidFileNameChars().Concat(Separators).Distinct().ToArray();

        // Linux file systems are case-sensitive; the default macOS and Windows ones are not.
        public static readonly StringComparison PathComparison =
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        public string RootPath { get; }
        private readonly string _realRoot;

        public PathResolver(IOptions<FileBrowserOptions> options, IWebHostEnvironment env)
            : this(System.IO.Path.IsPathRooted(options.Value.HomeDirectory)
                ? options.Value.HomeDirectory
                : System.IO.Path.Combine(env.ContentRootPath, options.Value.HomeDirectory)) { }

        public PathResolver(string homeDirectory) {
            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(homeDirectory));
            Directory.CreateDirectory(full);
            RootPath = full;
            _realRoot = GetRealPath(full);
        }

        /// <summary>Turns user input into the canonical form "/a/b" (root is "/").</summary>
        public static string Normalize(string? virtualPath) {
            if (string.IsNullOrWhiteSpace(virtualPath)) return "/";
            var segments = virtualPath.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments) {
                if (segment is "." or "..") {
                    throw FileBrowserException.BadRequest("Relative path segments ('.' and '..') are not allowed.");
                }
                if (segment.Any(char.IsControl)) {
                    throw FileBrowserException.BadRequest("The path contains control characters.");
                }
            }
            return "/" + string.Join('/', segments);
        }

        /// <summary>Maps a virtual path to disk. Throws 403 if the result would escape the home directory.</summary>
        public ResolvedPath Resolve(string? virtualPath) {
            var normalized = Normalize(virtualPath);
            var full = normalized == "/"
                ? RootPath
                : System.IO.Path.GetFullPath(System.IO.Path.Combine(RootPath, normalized.TrimStart('/')));

            if (!IsWithin(full, RootPath)) {
                throw FileBrowserException.Forbidden("The path is outside the home directory.");
            }
            // A link inside the home can still point anywhere; check where it really lands.
            if (!IsWithin(GetRealPath(full), _realRoot)) {
                throw FileBrowserException.Forbidden("The path leads outside the home directory through a link.");
            }
            return new ResolvedPath(normalized, full);
        }

        public ResolvedPath ResolveExistingDirectory(string? virtualPath) {
            var p = Resolve(virtualPath);
            if (!Directory.Exists(p.FullPath)) throw FileBrowserException.NotFound(p.VirtualPath);
            return p;
        }

        public ResolvedPath ResolveExisting(string? virtualPath) {
            var p = Resolve(virtualPath);
            if (!File.Exists(p.FullPath) && !Directory.Exists(p.FullPath)) throw FileBrowserException.NotFound(p.VirtualPath);
            return p;
        }

        /// <summary>Resolves "parent/name" after checking that <paramref name="name"/> is one plain file name.</summary>
        public ResolvedPath ResolveChild(ResolvedPath parent, string? name) {
            ValidateName(name);
            return Resolve(parent.IsRoot ? "/" + name : parent.VirtualPath + "/" + name);
        }

        public static void ValidateName(string? name) {
            if (string.IsNullOrWhiteSpace(name) || name is "." or "..") {
                throw FileBrowserException.BadRequest("A name is required.");
            }
            if (name.Length > 255) throw FileBrowserException.BadRequest("The name is longer than 255 characters.");
            if (name != name.Trim()) throw FileBrowserException.BadRequest("The name cannot start or end with spaces.");
            if (name.IndexOfAny(InvalidNameChars) >= 0) {
                throw FileBrowserException.BadRequest($"'{name}' contains a character that is not allowed in a name.");
            }
        }

        public string ToVirtual(string fullPath) {
            var full = System.IO.Path.TrimEndingDirectorySeparator(fullPath);
            if (full.Equals(RootPath, PathComparison)) return "/";
            if (!IsWithin(full, RootPath)) throw new InvalidOperationException($"{fullPath} is not under the home directory.");
            return "/" + full[(RootPath.Length + 1)..].Replace('\\', '/');
        }

        public static bool IsWithin(string path, string root) =>
            path.Equals(root, PathComparison) ||
            path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(root) + System.IO.Path.DirectorySeparatorChar, PathComparison);

        /// <summary>
        /// Follows every symbolic link along the path (not only the last part, which is all that
        /// <see cref="FileSystemInfo.ResolveLinkTarget"/> does). Parts that do not exist yet are kept as they are,
        /// so the check also works for a file that is about to be created.
        /// </summary>
        internal static string GetRealPath(string fullPath, int depth = 0) {
            // Same limit as Linux's MAXSYMLINKS; a deeper chain is almost certainly a loop.
            if (depth > 40) throw FileBrowserException.Forbidden("Too many levels of symbolic links.");
            var root = System.IO.Path.GetPathRoot(fullPath)!;
            var current = root;
            var parts = fullPath[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++) {
                var next = System.IO.Path.Combine(current, parts[i]);
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (!info.Exists) {
                    // Nothing on disk past this point can be a link.
                    return System.IO.Path.Combine(new[] { next }.Concat(parts.Skip(i + 1)).ToArray());
                }
                if (info.LinkTarget == null) {
                    current = next;
                    continue;
                }
                // The target can itself sit under another link (macOS: /tmp -> /private/tmp), so resolve it again.
                var target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next;
                current = GetRealPath(target, depth + 1);
            }
            return System.IO.Path.TrimEndingDirectorySeparator(current);
        }
    }
}
