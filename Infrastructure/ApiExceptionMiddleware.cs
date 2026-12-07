using System.Text.Json;

namespace TestProject.Infrastructure {
    /// <summary>
    /// Gives every API error the same JSON shape: { "status": 404, "error": "..." }.
    /// Known failures keep their message; anything unexpected is logged and hidden behind a 500.
    /// </summary>
    public sealed class ApiExceptionMiddleware {
        private readonly RequestDelegate _next;
        private readonly ILogger<ApiExceptionMiddleware> _logger;

        public ApiExceptionMiddleware(RequestDelegate next, ILogger<ApiExceptionMiddleware> logger) {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context) {
            try {
                await _next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) {
                // The browser went away (for example, a search was superseded). Nothing to report.
            }
            catch (Exception ex) {
                var (status, message) = Classify(ex);
                if (status >= 500) {
                    _logger.LogError(ex, "Unhandled error for {Method} {Path}", context.Request.Method, context.Request.Path);
                }
                if (context.Response.HasStarted) {
                    // A download or zip stream already sent headers; the only option left is to abort.
                    context.Abort();
                    return;
                }
                context.Response.Clear();
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(new { status, error = message }));
            }
        }

        private static (int Status, string Message) Classify(Exception ex) => ex switch {
            FileBrowserException fb => (fb.StatusCode, fb.Message),
            UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "The server does not have permission for this item."),
            FileNotFoundException or DirectoryNotFoundException => (StatusCodes.Status404NotFound, "The item no longer exists."),
            IOException io when IsFileInUse(io) => (StatusCodes.Status409Conflict, "The item is in use by another process."),
            BadHttpRequestException bad => (bad.StatusCode, bad.Message),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected server error."),
        };

        // HResult 32 = sharing violation, 33 = lock violation (Windows); harmless elsewhere.
        private static bool IsFileInUse(IOException io) => (io.HResult & 0xFFFF) is 32 or 33;
    }
}
