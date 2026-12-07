using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using TestProject.Infrastructure;
using TestProject.Models;
using TestProject.Services;

namespace TestProject.Controllers {
    /// <summary>Endpoints that change the file system. The rules live in <see cref="FileOperationsService"/>.</summary>
    [ApiController]
    [Route("api")]
    public sealed class FilesController : ControllerBase {
        private readonly FileOperationsService _ops;

        public FilesController(FileOperationsService ops) => _ops = ops;

        /// <summary>
        /// POST /api/upload?path=/docs (multipart/form-data, one or more files).
        ///
        /// The body is read section by section with <see cref="MultipartReader"/> instead of model
        /// binding to IFormFile: model binding buffers each file (in memory, then a temp file) before
        /// the action even starts. Streaming writes each byte once, straight to its final folder,
        /// and the per-file size limit is enforced while reading.
        /// </summary>
        [HttpPost("upload")]
        [DisableFormValueModelBinding]
        [DisableRequestSizeLimit] // the limit is per file, checked in FileOperationsService
        [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
        public async Task<UploadResult> Upload([FromQuery] string? path, CancellationToken ct) {
            if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var mediaType) ||
                !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)) {
                throw FileBrowserException.BadRequest("Send the files as multipart/form-data.");
            }
            var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
            if (string.IsNullOrEmpty(boundary)) throw FileBrowserException.BadRequest("The multipart boundary is missing.");

            var reader = new MultipartReader(boundary, Request.Body);
            var saved = new List<EntryDto>();
            MultipartSection? section;
            while ((section = await reader.ReadNextSectionAsync(ct)) != null) {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                    !disposition.IsFileDisposition()) {
                    continue; // ignore ordinary form fields
                }
                var fileName = disposition.FileNameStar.Value ?? disposition.FileName.Value;
                saved.Add(await _ops.SaveUploadAsync(path, HeaderUtilities.RemoveQuotes(fileName).Value, section.Body, ct));
            }
            if (saved.Count == 0) throw FileBrowserException.BadRequest("The request did not contain a file.");
            return new UploadResult(saved);
        }

        /// <summary>POST /api/folders { "path": "/docs", "name": "New folder" }</summary>
        [HttpPost("folders")]
        public EntryDto CreateFolder([FromBody] CreateFolderRequest request) =>
            _ops.CreateFolder(request.Path, request.Name);

        /// <summary>POST /api/rename { "path": "/docs/a.txt", "newName": "b.txt" }</summary>
        [HttpPost("rename")]
        public EntryDto Rename([FromBody] RenameRequest request) =>
            _ops.Rename(request.Path, request.NewName);

        /// <summary>POST /api/move { "sources": ["/a.txt", "/b"], "destination": "/archive" }</summary>
        [HttpPost("move")]
        public TransferResult Move([FromBody] TransferRequest request) => new(_ops.Move(request));

        /// <summary>POST /api/copy { "sources": [...], "destination": "/archive" }</summary>
        [HttpPost("copy")]
        public TransferResult Copy([FromBody] TransferRequest request) => new(_ops.Copy(request));

        /// <summary>DELETE /api/entries?path=/a.txt&amp;path=/old : delete one or more items.</summary>
        [HttpDelete("entries")]
        public object Delete([FromQuery(Name = "path")] string[] paths) =>
            new { deleted = _ops.Delete(new DeleteRequest(paths)) };
    }
}
