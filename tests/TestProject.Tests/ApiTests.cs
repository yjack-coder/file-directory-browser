using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using TestProject.Models;

namespace TestProject.Tests;

/// <summary>End-to-end through the real HTTP pipeline (routing, middleware, JSON, multipart).</summary>
public class ApiTests : IDisposable {
    private readonly TempHome _home = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public ApiTests() {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FileBrowser:HomeDirectory", _home.Root));
        _client = _factory.CreateClient();
    }

    public void Dispose() {
        _client.Dispose();
        _factory.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task Upload_then_browse_then_download() {
        using var form = new MultipartFormDataContent {
            { new ByteArrayContent("hello"u8.ToArray()), "file", "hello.txt" },
        };
        var upload = await _client.PostAsync("/api/upload?path=/", form);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);

        var listing = await _client.GetFromJsonAsync<DirectoryListing>("/api/browse?path=/");
        Assert.Equal("hello.txt", Assert.Single(listing!.Entries).Name);

        Assert.Equal("hello", await _client.GetStringAsync("/api/download?path=/hello.txt"));
    }

    [Fact]
    public async Task Errors_are_json_with_the_right_status() {
        var res = await _client.GetAsync("/api/browse?path=/../../etc");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<Dictionary<string, object>>();
        Assert.Contains("error", body!.Keys);

        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/browse?path=/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/no-such-route")).StatusCode);
    }

    [Fact]
    public async Task Html_is_never_served_as_html_inline() {
        _home.Write("/x.html", "<script>alert(1)</script>");
        var res = await _client.GetAsync("/api/download?path=/x.html&inline=true");
        Assert.Equal("text/plain", res.Content.Headers.ContentType!.MediaType);
        Assert.Contains("sandbox", res.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task Range_requests_are_supported() {
        _home.Write("/r.txt", "0123456789");
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/download?path=/r.txt");
        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(2, 4);
        var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.PartialContent, res.StatusCode);
        Assert.Equal("234", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Folder_download_is_a_zip() {
        _home.Write("/f/a.txt", "a");
        _home.Write("/f/sub/b.txt", "b");
        var bytes = await _client.GetByteArrayAsync("/api/download?path=/f");
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
        Assert.Equal(new[] { "a.txt", "sub/b.txt" }, zip.Entries.Select(e => e.FullName).OrderBy(n => n));
    }
}
