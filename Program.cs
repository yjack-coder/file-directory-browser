using TestProject.Infrastructure;
using TestProject.Services;

namespace TestProject {
    public class Program {
        public static void Main(string[] args) {
            var builder = WebApplication.CreateBuilder(args);

            // Settings: appsettings.json "FileBrowser" section, overridable by environment variables
            // (FileBrowser__HomeDirectory=/some/folder) or the command line (--FileBrowser:HomeDirectory=...).
            builder.Services.Configure<FileBrowserOptions>(builder.Configuration.GetSection(FileBrowserOptions.SectionName));

            // One instance each: they hold the caches that make browsing and search fast.
            builder.Services.AddSingleton<PathResolver>();
            builder.Services.AddSingleton<DirectorySizeCache>();
            builder.Services.AddSingleton<FileIndex>();
            builder.Services.AddSingleton<FileSystemService>();
            builder.Services.AddSingleton<SearchService>();
            builder.Services.AddSingleton<FileOperationsService>();
            builder.Services.AddHostedService<FileSystemWatcherService>();

            builder.Services.AddControllers();
            builder.Services.AddResponseCompression(o => o.EnableForHttps = true); // listings are repetitive JSON

            var app = builder.Build();

            app.UseMiddleware<ApiExceptionMiddleware>();
            app.UseResponseCompression();
            app.UseDefaultFiles(); // "/" serves wwwroot/index.html
            app.UseStaticFiles(new StaticFileOptions {
                // The JS modules have no version in their names, so the browser must check for a newer
                // copy each time. With ETags that check is a cheap 304, not a full download.
                OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
            });
            app.MapControllers();
            // Unknown /api/* routes are API errors, not the app shell.
            app.Map("/api/{**rest}", (HttpContext ctx) => Results.Json(new { status = 404, error = "Unknown API route." }, statusCode: 404));

            app.Run();
        }
    }
}
