import { h, render } from "../core/dom.js";
import { formatBytes, plural } from "../core/format.js";

/** Counts and sizes for the current view (requirement), plus selection totals and search timing. */
export class StatusBar {
  constructor() {
    this.left = h("span", { class: "status-left", "aria-live": "polite" });
    this.right = h("span", { class: "status-right" });
    this.el = h("footer", { class: "status-bar" }, this.left, this.right);
  }

  /**
   * @param summary {fileCount, folderCount, totalBytes} from the API
   * @param extra   optional {selection: entries[], search: SearchResponse}
   */
  update(summary, { selection = [], search = null } = {}) {
    const parts = [
      plural(summary.folderCount, "folder"),
      plural(summary.fileCount, "file"),
      formatBytes(summary.totalBytes),
    ];
    if (search) {
      parts.unshift(search.truncated ? `Top ${search.results.length} matches` : "Matches:");
    }
    render(this.left, parts.join(" · "));

    const right = [];
    if (selection.length) {
      const bytes = selection.reduce((sum, e) => sum + (e.size ?? 0), 0);
      right.push(`${plural(selection.length, "item")} selected (${formatBytes(bytes)})`);
    }
    if (search) {
      right.push(`${search.elapsedMs} ms · ${search.fromIndex ? "index" : "disk scan"}`);
    }
    render(this.right, right.join("   ·   "));
  }

  message(text) {
    render(this.left, text);
    render(this.right);
  }
}
