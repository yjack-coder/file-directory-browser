using System.IO.Compression;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;
using TestProject.Infrastructure;
using TestProject.Models;
using TestProject.Services;

namespace TestProject.Controllers {
    /// <summary>Read-only endpoints: browse, search, describe, download, status.</summary>
    [ApiController]
    [Route("api")]
    public sealed class BrowseController : ControllerBase {
        private readonly FileSystemService _fs;
        private readonly SearchService _search;
        private readonly PathResolver _paths;
        private readonly FileIndex _index;
        private readonly DirectorySizeCache _sizes;
        private readonly FileBrowserOptions _options;

        private static readonly FileExtensionContentTypeProvider ContentTypes = new();

        // Types the browser may render inline. Anything else (HTML, SVG, JS...) could run script on
        // our origin, so it is only ever sent as a download or as plain text.
        private static readonly HashSet<string> InlineSafe = new(StringComparer.OrdinalIgnoreCase) {
            "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "application/pdf",
            "audio/mpeg", "audio/wav", "video/mp4", "video/webm",
        };

        public BrowseController(FileSystemService fs, SearchService search, PathResolver paths,
            FileIndex index, DirectorySizeCache sizes, IOptions<FileBrowserOptions> options) {
            _fs = fs;
            _search = search;
            _paths = paths;
            _index = index;
            _sizes = sizes;
            _options = options.Value;
        }

        /// <summary>GET /api/browse?path=/docs : the folder's entries plus counts and sizes.</summary>
        [HttpGet("browse")]
        public Task<DirectoryListing> Browse([FromQuery] string? path, CancellationToken ct) =>
            _fs.ListAsync(path, ct);

        /// <summary>GET /api/search?path=/docs&amp;q=*.csv size&gt;1mb : search below a folder.</summary>
        [HttpGet("search")]
        public Task<SearchResponse> Search([FromQuery] string? path, [FromQuery] string? q, [FromQuery] int? limit, CancellationToken ct) =>
            _search.SearchAsync(path, q, limit, ct);

        /// <summary>GET /api/entry?path=/docs/a.txt : metadata for one item.</summary>
        [HttpGet("entry")]
        public EntryDto Entry([FromQuery] string? path) => _fs.Describe(path ?? "/");

        /// <summary>
        /// GET /api/download?path=... : a file (with HTTP range support, so large downloads resume
        /// and video can seek) or a folder (streamed as a .zip, never built in memory or on disk).
        /// With inline=true, safe types are shown in the browser and text is sent as text/plain.
        /// </summary>
        [HttpGet("download")]
        [HttpHead("download")]
        public async Task<IActionResult> Download([FromQuery] string? path, [FromQuery] bool inline = false) {
            var item = _paths.ResolveExisting(path);

            if (Directory.Exists(item.FullPath)) {
                var zipName = (item.IsRoot ? "home" : item.Name) + ".zip";
                await StreamZipAsync(item.FullPath, zipName);
                return new EmptyResult();
            }

            if (!ContentTypes.TryGetContentType(item.FullPath, out var contentType)) {
                contentType = "application/octet-stream";
            }
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            if (!inline) {
                return PhysicalFile(item.FullPath, contentType, item.Name, enableRangeProcessing: true);
            }
            if (!InlineSafe.Contains(contentType)) {
                // Show the bytes as text; the sandbox stops any HTML from running even if a browser tries.
                Response.Headers["Content-Security-Policy"] = "sandbox";
                contentType = "text/plain; charset=utf-8";
            }
            return PhysicalFile(item.FullPath, contentType, enableRangeProcessing: true);
        }

        /// <summary>GET /api/status : what the server is doing (shown in the UI footer).</summary>
        [HttpGet("status")]
        public object Status() => new {
            home = Path.GetFileName(_paths.RootPath),
            indexReady = _options.EnableSearchIndex && _index.IsReady,
            indexedEntries = _index.Count,
            cachedFolderSizes = _sizes.CachedFolderCount,
            maxUploadBytes = _options.MaxUploadBytes,
        };

        private async Task StreamZipAsync(string folder, string zipName) {
            Response.ContentType = "application/zip";
            Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition {
                FileName = zipName, DispositionType = "attachment",
            }.ToString();
            // ZipArchive writes its central directory with synchronous calls at the end.
            var bodyControl = HttpContext.Features.Get<IHttpBodyControlFeature>();
            if (bodyControl != null) bodyControl.AllowSynchronousIO = true;

            var ct = HttpContext.RequestAborted;
            using var zip = new ZipArchive(Response.Body, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", FileIndex.WalkOptions)) {
                ct.ThrowIfCancellationRequested();
                var entryName = Path.GetRelativePath(folder, file.FullName).Replace('\\', '/');
                var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                entry.LastWriteTime = file.LastWriteTime;
                await using var input = file.OpenRead();
                await using var output = entry.Open();
                await input.CopyToAsync(output, ct);
            }
        }
    }
}
