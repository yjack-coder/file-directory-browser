// Side panel that shows one file: text (first 256 KB only, via an HTTP Range request),
// images, PDF, audio/video, and GeoJSON drawn on a canvas. Anything else gets details + download.

import { h, render, Emitter } from "../core/dom.js";
import { formatBytes, formatDate, iconFor } from "../core/format.js";
import { GeoJsonView } from "./GeoJsonView.js";

const TEXT_LIMIT = 256 * 1024;
const GEOJSON_LIMIT = 30 * 1024 * 1024;

const TEXT_EXT = new Set(["txt", "md", "csv", "tsv", "log", "json", "xml", "yml", "yaml", "ini", "cfg", "toml",
  "js", "mjs", "ts", "cs", "py", "java", "c", "h", "cpp", "go", "rs", "rb", "sh", "sql", "css", "html", "htm", "svg"]);
const IMAGE_EXT = new Set(["png", "jpg", "jpeg", "gif", "webp", "bmp"]);
const MEDIA = { mp4: "video", webm: "video", mp3: "audio", wav: "audio" };

/** Events: "close". */
export class PreviewPane extends Emitter {
  #controller = null; // aborts the previous preview's fetch when the user moves on quickly

  constructor(api) {
    super();
    this.api = api;
    this.title = h("h3", { class: "preview-title" });
    this.meta = h("div", { class: "preview-meta" });
    this.body = h("div", { class: "preview-body" });
    this.el = h("aside", { class: "preview", hidden: true, "aria-label": "Preview" },
      h("header", { class: "preview-header" },
        this.title,
        h("button", { class: "btn small", "aria-label": "Close preview", onclick: () => this.emit("close") }, "✕")),
      this.meta,
      this.body);
  }

  hide() {
    this.#controller?.abort();
    this.el.hidden = true;
    render(this.body);
  }

  async show(entry) {
    this.#controller?.abort();
    const controller = (this.#controller = new AbortController());
    this.el.hidden = false;
    render(this.title, h("span", { "aria-hidden": "true" }, iconFor(entry)), " ", entry.name);
    render(this.meta,
      h("span", {}, formatBytes(entry.size)),
      h("span", {}, formatDate(entry.modified)),
      h("a", { class: "btn small", href: this.api.downloadUrl(entry.path), download: entry.name }, "⬇ Download"));
    render(this.body, h("p", { class: "muted" }, "Loading…"));

    try {
      const ext = entry.extension ?? "";
      if (entry.isDirectory) {
        render(this.body, h("p", {}, `Folder with ${entry.itemCount ?? "?"} items.`));
      } else if (ext === "geojson" || (ext === "json" && /geo/i.test(entry.name))) {
        await this.#showGeoJson(entry, controller.signal);
      } else if (IMAGE_EXT.has(ext)) {
        render(this.body, h("img", { class: "preview-image", src: this.api.downloadUrl(entry.path, true), alt: entry.name }));
      } else if (ext === "pdf") {
        render(this.body, h("iframe", { class: "preview-frame", src: this.api.downloadUrl(entry.path, true), title: entry.name }));
      } else if (MEDIA[ext]) {
        render(this.body, h(MEDIA[ext], { class: "preview-media", controls: true, src: this.api.downloadUrl(entry.path, true) }));
      } else if (TEXT_EXT.has(ext) || entry.size < 64 * 1024) {
        await this.#showText(entry, controller.signal);
      } else {
        render(this.body, h("p", { class: "muted" }, "No preview for this type. Use Download."));
      }
    } catch (err) {
      if (err.name === "AbortError") return;
      render(this.body, h("p", { class: "error" }, `Cannot preview: ${err.message}`));
    }
  }

  async #showText(entry, signal) {
    const { text, totalBytes, truncated } = await this.api.readHead(entry.path, TEXT_LIMIT, signal);
    if (looksBinary(text)) {
      render(this.body, h("p", { class: "muted" }, "This looks like a binary file. Use Download."));
      return;
    }
    const isCsv = entry.extension === "csv" || entry.extension === "tsv";
    render(this.body,
      isCsv ? csvTable(text, entry.extension === "tsv" ? "\t" : ",") : h("pre", { class: "preview-text" }, text),
      truncated ? h("p", { class: "muted" }, `Showing the first ${formatBytes(TEXT_LIMIT)} of ${formatBytes(totalBytes)}.`) : null);
  }

  async #showGeoJson(entry, signal) {
    if (entry.size > GEOJSON_LIMIT) {
      render(this.body, h("p", { class: "muted" }, `Too large to draw in the browser (${formatBytes(entry.size)}).`));
      return;
    }
    const text = await this.api.readText(entry.path, signal);
    const view = new GeoJsonView();
    render(this.body, view.el);
    const t0 = performance.now();
    const info = view.load(text);
    const ms = Math.round(performance.now() - t0);
    this.body.append(h("p", { class: "muted" },
      `${info.name ? info.name + " · " : ""}${info.drawn.toLocaleString()} features drawn (parsed and projected in ${ms} ms)`));
  }
}

function looksBinary(text) {
  const sample = text.slice(0, 2000);
  let odd = 0;
  for (const ch of sample) if (ch === "\u0000" || ch === "�") odd++;
  return odd > sample.length * 0.02;
}

/** Renders the first 200 rows of a CSV as a table. Handles quoted fields with commas and "" escapes. */
function csvTable(text, sep) {
  const rows = [];
  let row = [];
  let field = "";
  let quoted = false;
  for (let i = 0; i < text.length && rows.length < 200; i++) {
    const c = text[i];
    if (quoted) {
      if (c === '"' && text[i + 1] === '"') { field += '"'; i++; }
      else if (c === '"') quoted = false;
      else field += c;
    } else if (c === '"') quoted = true;
    else if (c === sep) { row.push(field); field = ""; }
    else if (c === "\n" || c === "\r") {
      if (c === "\r" && text[i + 1] === "\n") i++;
      row.push(field); field = "";
      rows.push(row); row = [];
    } else field += c;
  }
  if (field || row.length) { row.push(field); rows.push(row); }
  const [head = [], ...body] = rows;
  return h("div", { class: "preview-table-wrap" },
    h("table", { class: "preview-table" },
      h("thead", {}, h("tr", {}, head.map((c) => h("th", {}, c)))),
      h("tbody", {}, body.map((r) => h("tr", {}, r.map((c) => h("td", {}, c)))))));
}
