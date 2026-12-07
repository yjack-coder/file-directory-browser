namespace TestProject.Infrastructure {
    /// <summary>
    /// An expected failure that maps to a specific HTTP status.
    /// Services throw these; <see cref="ApiExceptionMiddleware"/> turns them into JSON.
    /// </summary>
    public class FileBrowserException : Exception {
        public int StatusCode { get; }

        public FileBrowserException(int statusCode, string message) : base(message) {
            StatusCode = statusCode;
        }

        public static FileBrowserException NotFound(string path) =>
            new(StatusCodes.Status404NotFound, $"'{path}' does not exist.");

        public static FileBrowserException Forbidden(string message) =>
            new(StatusCodes.Status403Forbidden, message);

        public static FileBrowserException BadRequest(string message) =>
            new(StatusCodes.Status400BadRequest, message);

        public static FileBrowserException Conflict(string message) =>
            new(StatusCodes.Status409Conflict, message);

        public static FileBrowserException TooLarge(string message) =>
            new(StatusCodes.Status413PayloadTooLarge, message);
    }
}
