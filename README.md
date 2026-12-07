# File & Directory Browser

A single-page app to browse, search, upload, download and manage the files in one folder on a
web server. The back end is an ASP.NET Core 8 Web API in C#. The front end is vanilla JavaScript
(ES modules, no UI library, no build step) that renders all HTML in the browser.

It starts from the provided `TestProject` template (same project and solution names).

## Run it

```bash
dotnet run                      # then open http://localhost:5120
dotnet test TestProject.sln     # 56 unit + HTTP tests
```

Builds with the .NET 8 SDK from the command line, Visual Studio 2022+, Rider or VS Code.

**Home directory.** The server exposes one folder as `/`. Set it in `appsettings.json`:

```json
"FileBrowser": { "HomeDirectory": "SampleHome", "MaxUploadBytes": 1073741824, "MaxSearchResults": 500, "EnableSearchIndex": true }
```

or override it without editing files:

```bash
FileBrowser__HomeDirectory=/path/to/folder dotnet run
dotnet run --FileBrowser:HomeDirectory=/path/to/folder
```

A relative path is resolved against the project folder. The default, `SampleHome/`, has demo files.

## Requirements

| Requirement | Where |
|---|---|
| Web API to browse and search files and folders, returning JSON | `Controllers/BrowseController.cs`, `Services/FileSystemService.cs`, `Services/SearchService.cs` |
| Configurable home directory | `Infrastructure/FileBrowserOptions.cs`, `Services/PathResolver.cs` |
| Deep-linkable URLs (UI state in the URL) | `wwwroot/js/core/urlState.js` |
| Single-page app, HTML rendered client-side, no UI library | `wwwroot/js/**` (helper `h()` in `core/dom.js`) |
| Upload and download from the browser | `FilesController.Upload` (streaming multipart), `BrowseController.Download` (range support), `components/UploadManager.js` |
| File and folder counts and sizes for the current view | `Models/ApiModels.cs` `ViewSummary`, `Services/DirectorySizeCache.cs`, `components/StatusBar.js` |
| **Bonus:** whole component in a dialog with a trigger button | `wwwroot/index.html`, `js/main.js` (native `<dialog>`) |
| **Bonus:** delete, move, copy | `Services/FileOperationsService.cs`, `FilesController`, folder picker and drag-and-drop in the UI |
| **Bonus:** performance | in-memory search index, incremental folder-size cache, virtualized list, streaming I/O (numbers below) |
| **Bonus:** cool stuff | search language, GeoJSON map preview on canvas, folder download as zip, drag-and-drop folders |

## How to use it

Click **Open file browser**. Then:

* **Browse:** double-click a folder or press Enter. Breadcrumbs, the ↑ button, Alt+↑ or Backspace go up.
* **Deep links:** every view has its own URL, for example
  `/?open=1&path=/Documents/Reports&q=*.csv&sort=size&dir=desc&preview=/Documents/Reports/2026/budget.csv`.
  Reload, Back/Forward, bookmarks and shared links all show the same screen.
* **Search** (searches below the current folder):

  | Query | Meaning |
  |---|---|
  | `report` | name contains "report" (case-insensitive) |
  | `"annual report"` | exact phrase |
  | `*.csv`, `data_??.txt` | wildcards over the whole name |
  | `ext:pdf,png` | extension is one of these |
  | `type:folder`, `type:file` | only folders or only files |
  | `size>10mb`, `size<=2kb` | file size (powers of 1024) |
  | `modified>2026-01-01` | last-modified date |

  Terms combine with AND, for example `ext:png size>40kb`.
* **Select:** click, Cmd/Ctrl+click, Shift+click, arrow keys, Cmd/Ctrl+A.
* **Upload:** the Upload button, or drop files or whole folders on the list. Name collisions never
  overwrite: the new file becomes `name (1).ext`.
* **Download:** files download directly (resumable). Folders download as a zip that is streamed
  while it is built.
* **Rename** (F2), **Delete** (Delete key, with confirmation), **Copy to… / Move to…** (folder
  picker). You can also drag rows onto a folder row or a breadcrumb to move them.
* **Preview:** text (first 256 KB, CSV as a table), images, PDF, audio/video, and **GeoJSON drawn
  on a canvas** with pan, zoom and hover details. Try `SampleHome/Geo`.

## Architecture

```
Browser (vanilla JS modules)                      ASP.NET Core 8
─────────────────────────────                     ─────────────────────────────────────────────
main.js       dialog + trigger                    ApiExceptionMiddleware  one JSON error shape
app.js        controller: URL → fetch → render    BrowseController        browse/search/entry/download/status
core/urlState URL is the single source of truth   FilesController         upload/folders/rename/move/copy/delete
core/api      fetch + XHR (upload progress)              │
core/dom      h() element builder, no innerHTML   PathResolver            the security boundary
components/   FileTable (virtualized), Toolbar,   FileSystemService       listings
              Breadcrumbs, StatusBar, Preview,    SearchService           query → top-K results
              GeoJsonView, UploadManager,         SearchQuery             hand-written query parser
              FolderPicker, Modal, Toasts         FileOperationsService   all writes
                                                  DirectorySizeCache      incremental folder sizes
                                                  FileIndex               in-memory metadata index
                                                  FileSystemWatcherService keeps both caches current
```

### API

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/browse?path=/docs` | folder entries + `summary` (file count, folder count, total bytes) |
| GET | `/api/search?path=/docs&q=*.csv&limit=100` | ranked results + summary + `truncated`, `fromIndex`, `elapsedMs` |
| GET | `/api/entry?path=/docs/a.txt` | metadata for one item |
| GET, HEAD | `/api/download?path=…[&inline=true]` | file (HTTP ranges) or folder (streamed zip) |
| GET | `/api/status` | index state, cache size, upload limit |
| POST | `/api/upload?path=/docs` | multipart, one or more files, streamed to disk |
| POST | `/api/folders` `{path, name}` | new folder |
| POST | `/api/rename` `{path, newName}` | rename |
| POST | `/api/move`, `/api/copy` `{sources: [], destination}` | batch move / copy |
| DELETE | `/api/entries?path=/a&path=/b` | batch delete |

Errors always look like `{"status": 404, "error": "'/nope' does not exist."}`.

## Design decisions

**Security.** The client only sees virtual paths (`/docs/a.txt`), never server paths.
`PathResolver` rejects `.` and `..` segments, checks that the result stays under the home
directory, and follows every symbolic link along the path to make sure the real target is still
inside (a link to `/etc` inside the home is refused with 403). Names for new items are validated
separately. Inline previews are only sent with their real type for safe media types; anything else
(HTML, SVG, scripts) is sent as `text/plain` with `Content-Security-Policy: sandbox` and `nosniff`.
The UI never uses `innerHTML`, so file names cannot inject markup.

**Writes never lose data.** Uploads stream into a hidden temporary file and are renamed into place
only when complete, so a cancelled upload leaves nothing behind. Uploads, copies and moves pick a
free name instead of overwriting. A folder cannot be moved or copied into itself. The home folder
cannot be renamed or deleted. A batch is validated completely before anything on disk changes.

**URL as state.** The UI writes all of its state to the URL and renders only from the URL. Clicks,
Back/Forward and pasted links all go through the same code path, so they cannot disagree.
Navigation adds a history entry; refining a search or re-sorting replaces it, so Back does not
step through every keystroke.

**Streaming everywhere.** Uploads use `MultipartReader` directly instead of `IFormFile` model
binding (which buffers the whole file first). Downloads use range processing. Folder zips are
written straight to the response.

### Performance

Measured on a MacBook Pro (M5) with a generated tree of 120,000 files in 202 folders, plus one
folder with 20,000 files. Times are server-side or end-to-end on localhost.

| Operation | Result |
|---|---|
| Build the search index at startup (background, does not delay startup) | 120,202 entries in 219 ms |
| Search 120k entries from the index (`*.csv`, `report_042`, `ext:png size>40`) | 38–73 ms |
| Same search walking the disk (index off) | about 250 ms |
| List the 20,000-file folder | 64 ms; 308 KB with compression (3.2 MB uncompressed JSON) |
| Root listing with recursive sizes of 120k files, first time | 260–310 ms |
| Same, cached | about 2 ms |
| Same, after a file changed 3 levels deep | 8–15 ms (195 ms before the size cache became incremental) |
| Browser: rows in the DOM while showing the 20,000-file folder | 31 |

How:

* **Search index.** `FileIndex` keeps name, size and date of every entry in memory (no contents).
  A linear scan of memory is fast enough at this scale and is much easier to keep correct than a
  trie or inverted index. Results keep only the best N hits in a bounded priority queue, so a
  query that matches everything still uses little memory. Until the index is built, search walks
  the disk, so it works from the first second.
* **Incremental folder sizes.** A folder's size = its own files + the cached sizes of its
  subfolders. A change invalidates only the changed folder and its ancestors; every sibling
  subtree is reused from the cache. Concurrent requests for the same folder share one computation.
* **Cache invalidation.** Changes made through the API update the caches immediately. Changes made
  outside the app (Finder, scripts) arrive through `FileSystemWatcher`. If the OS drops events
  (buffer overflow), the caches are cleared and the index is rebuilt.
* **Client.** The list is virtualized (only visible rows exist). Sorting happens in the browser
  without a request. Search is debounced, and a new request aborts the previous one, so a slow old
  response can never overwrite a newer one. Up to 3 uploads run in parallel.

## Tests

`tests/TestProject.Tests` (xUnit, 56 tests): path traversal and symlink escape, name validation,
the search language, ranking and truncation, index vs. disk search giving the same results,
folder-size caching, upload limits and collision naming, copy/move rules, and end-to-end HTTP
tests with `WebApplicationFactory` (multipart upload, JSON errors, range requests, zip download,
HTML served as text).

## Sample data

`SampleHome/Geo` contains two GeoJSON files exported from my earlier project
[inland-waterbody-classification](https://github.com/yjack-coder/inland-waterbody-classification)
(rivers vs. lakes classified from shape). They are derived from the GRWL water mask
(Allen & Pavelsky 2018, CC BY 4.0). Each feature has its true class (`label`) and the model's
probability (`p_lake`); the preview outlines the model's mistakes in red.

## What I would do next

* Authentication and per-user home folders (today, anyone who can reach the server can change files).
* Persist the search index to disk to skip the startup scan on very large trees.
* Server-side paging for folders with hundreds of thousands of entries.
* Undo for delete (move to a `.trash` folder first).
