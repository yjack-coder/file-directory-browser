// The file list. Virtualised: only the rows in view (plus a small margin) exist in the DOM, so a
// folder with 50,000 entries scrolls as smoothly as one with 50. Sorting happens here in the
// browser: the data is already loaded, and re-sorting must not cost a round trip.

import { h, render, Emitter } from "../core/dom.js";
import { formatBytes, formatDate, iconFor, parentPath, plural } from "../core/format.js";

const ROW_HEIGHT = 34;
const OVERSCAN = 8;
const DRAG_TYPE = "application/x-filebrowser-paths";

const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: "base" });

const COMPARE = {
  name: (a, b) => collator.compare(a.name, b.name),
  size: (a, b) => (a.size ?? -1) - (b.size ?? -1),
  modified: (a, b) => a.modified.localeCompare(b.modified),
  type: (a, b) => collator.compare(a.extension ?? "", b.extension ?? "") || collator.compare(a.name, b.name),
};

/** Folders first, then the chosen key, then name as the tie-breaker so the order is stable. */
export function sortEntries(entries, key, dir) {
  const cmp = COMPARE[key] ?? COMPARE.name;
  const sign = dir === "desc" ? -1 : 1;
  return [...entries].sort((a, b) =>
    (b.isDirectory - a.isDirectory) || sign * cmp(a, b) || collator.compare(a.name, b.name));
}

/**
 * Events: "open" (entry), "selection" (entries[]), "sort" ({sort, dir}),
 *         "delete" (entries[]), "rename" (entry), "move" ({paths, destination}).
 */
export class FileTable extends Emitter {
  #entries = [];
  #selected = new Set(); // paths
  #anchor = -1;          // index where a shift-click range starts
  #cursor = -1;          // keyboard focus index
  #sort = { sort: "name", dir: "asc" };
  #showLocation = false;
  #frame = 0;

  constructor() {
    super();
    this.header = h("div", { class: "ft-header", role: "row" });
    this.spacer = h("div", { class: "ft-spacer" });
    this.rows = h("div", { class: "ft-rows", role: "rowgroup" });
    this.empty = h("div", { class: "ft-empty", hidden: true });
    this.viewport = h("div", {
      class: "ft-viewport",
      tabindex: 0,
      role: "grid",
      "aria-label": "Files",
      onscroll: () => this.#scheduleRender(),
      onkeydown: (e) => this.#onKey(e),
    }, this.spacer, this.rows, this.empty);
    this.el = h("div", { class: "file-table" }, this.header, this.viewport);
    new ResizeObserver(() => this.#scheduleRender()).observe(this.viewport);
  }

  /** @param entries from the API; options.showLocation adds a column with each hit's folder (search mode). */
  setData(entries, { sort, dir, showLocation = false, emptyText = "This folder is empty." }) {
    this.#sort = { sort, dir };
    this.#showLocation = showLocation;
    this.#entries = sortEntries(entries, sort, dir);
    // Keep the selection for items that are still here (e.g. after a refresh).
    const still = new Set(this.#entries.map((e) => e.path));
    for (const p of this.#selected) if (!still.has(p)) this.#selected.delete(p);
    this.#cursor = Math.min(this.#cursor, this.#entries.length - 1);
    this.empty.textContent = emptyText;
    this.empty.hidden = this.#entries.length > 0;
    this.spacer.style.height = `${this.#entries.length * ROW_HEIGHT}px`;
    this.#renderHeader();
    this.#renderRows();
    this.emit("selection", this.selection);
  }

  get selection() {
    return this.#entries.filter((e) => this.#selected.has(e.path));
  }

  select(paths) {
    this.#selected = new Set(paths);
    const i = this.#entries.findIndex((e) => this.#selected.has(e.path));
    if (i >= 0) {
      this.#cursor = this.#anchor = i;
      this.#scrollIntoView(i);
    }
    this.#renderRows();
    this.emit("selection", this.selection);
  }

  focus() {
    this.viewport.focus({ preventScroll: true });
  }

  // ------------------------------------------------------------ rendering

  #renderHeader() {
    const col = (key, label, cls) => {
      const active = this.#sort.sort === key;
      const arrow = active ? (this.#sort.dir === "asc" ? " ▲" : " ▼") : "";
      return h("button", {
        class: ["ft-col", cls, active && "active"],
        role: "columnheader",
        "aria-sort": active ? (this.#sort.dir === "asc" ? "ascending" : "descending") : "none",
        onclick: () => this.emit("sort", {
          sort: key,
          dir: active && this.#sort.dir === "asc" ? "desc" : "asc",
        }),
      }, label + arrow);
    };
    render(this.header,
      col("name", "Name", "c-name"),
      this.#showLocation ? h("span", { class: "ft-col c-loc" }, "Folder") : null,
      col("size", "Size", "c-size"),
      col("modified", "Modified", "c-date"));
    this.el.classList.toggle("with-location", this.#showLocation);
  }

  #scheduleRender() {
    if (this.#frame) return;
    this.#frame = requestAnimationFrame(() => {
      this.#frame = 0;
      this.#renderRows();
    });
  }

  #renderRows() {
    const top = this.viewport.scrollTop;
    const height = this.viewport.clientHeight || 400;
    const first = Math.max(0, Math.floor(top / ROW_HEIGHT) - OVERSCAN);
    const last = Math.min(this.#entries.length, Math.ceil((top + height) / ROW_HEIGHT) + OVERSCAN);
    const rows = [];
    for (let i = first; i < last; i++) rows.push(this.#row(this.#entries[i], i));
    this.rows.style.transform = `translateY(${first * ROW_HEIGHT}px)`;
    render(this.rows, rows);
  }

  #row(entry, index) {
    const selected = this.#selected.has(entry.path);
    const row = h("div", {
      class: ["ft-row", selected && "selected", index === this.#cursor && "cursor", entry.isDirectory && "is-dir"],
      role: "row",
      "aria-selected": String(selected),
      draggable: "true",
      dataset: { index: String(index) },
      onclick: (e) => this.#onClick(e, index),
      ondblclick: () => this.emit("open", entry),
      ondragstart: (e) => this.#onDragStart(e, entry),
    },
      h("span", { class: "c-name", title: entry.name },
        h("span", { class: "icon", "aria-hidden": "true" }, iconFor(entry)),
        h("span", { class: "label" }, entry.name)),
      this.#showLocation ? h("span", { class: "c-loc", title: parentPath(entry.path) }, parentPath(entry.path)) : null,
      h("span", { class: "c-size" }, entry.isDirectory && entry.itemCount != null
        ? `${formatBytes(entry.size)} · ${plural(entry.itemCount, "item")}`
        : formatBytes(entry.size)),
      h("span", { class: "c-date" }, formatDate(entry.modified)));

    if (entry.isDirectory) {
      // Dropping selected rows on a folder row moves them into it.
      row.addEventListener("dragover", (e) => {
        if (e.dataTransfer.types.includes(DRAG_TYPE)) {
          e.preventDefault();
          row.classList.add("drop-target");
        }
      });
      row.addEventListener("dragleave", () => row.classList.remove("drop-target"));
      row.addEventListener("drop", (e) => {
        row.classList.remove("drop-target");
        const paths = JSON.parse(e.dataTransfer.getData(DRAG_TYPE) || "[]").filter((p) => p !== entry.path);
        if (paths.length) {
          e.preventDefault();
          e.stopPropagation();
          this.emit("move", { paths, destination: entry.path });
        }
      });
    }
    return row;
  }

  // ------------------------------------------------------------ interaction

  #onClick(e, index) {
    const entry = this.#entries[index];
    if (e.shiftKey && this.#anchor >= 0) {
      const [a, b] = [Math.min(this.#anchor, index), Math.max(this.#anchor, index)];
      if (!(e.metaKey || e.ctrlKey)) this.#selected.clear();
      for (let i = a; i <= b; i++) this.#selected.add(this.#entries[i].path);
    } else if (e.metaKey || e.ctrlKey) {
      if (this.#selected.has(entry.path)) this.#selected.delete(entry.path);
      else this.#selected.add(entry.path);
      this.#anchor = index;
    } else {
      this.#selected = new Set([entry.path]);
      this.#anchor = index;
    }
    this.#cursor = index;
    this.focus();
    this.#renderRows();
    this.emit("selection", this.selection);
  }

  #onDragStart(e, entry) {
    // Dragging an unselected row drags just that row.
    if (!this.#selected.has(entry.path)) {
      this.#selected = new Set([entry.path]);
      this.#renderRows();
      this.emit("selection", this.selection);
    }
    e.dataTransfer.effectAllowed = "move";
    e.dataTransfer.setData(DRAG_TYPE, JSON.stringify([...this.#selected]));
    e.dataTransfer.setData("text/plain", [...this.#selected].join("\n"));
  }

  #onKey(e) {
    const n = this.#entries.length;
    if (!n) return;
    const mod = e.metaKey || e.ctrlKey;
    const move = (to) => {
      e.preventDefault();
      this.#cursor = Math.max(0, Math.min(n - 1, to));
      if (e.shiftKey) {
        if (this.#anchor < 0) this.#anchor = this.#cursor;
        const [a, b] = [Math.min(this.#anchor, this.#cursor), Math.max(this.#anchor, this.#cursor)];
        this.#selected = new Set(this.#entries.slice(a, b + 1).map((x) => x.path));
      } else {
        this.#anchor = this.#cursor;
        this.#selected = new Set([this.#entries[this.#cursor].path]);
      }
      this.#scrollIntoView(this.#cursor);
      this.#renderRows();
      this.emit("selection", this.selection);
    };
    const page = Math.max(1, Math.floor(this.viewport.clientHeight / ROW_HEIGHT) - 1);

    switch (e.key) {
      case "ArrowDown": return move(this.#cursor + 1);
      case "ArrowUp": return move(this.#cursor - 1);
      case "PageDown": return move(this.#cursor + page);
      case "PageUp": return move(this.#cursor - page);
      case "Home": return move(0);
      case "End": return move(n - 1);
      case "Enter":
        if (this.#cursor >= 0) {
          e.preventDefault();
          this.emit("open", this.#entries[this.#cursor]);
        }
        return;
      case "Delete":
      case "Backspace":
        if (this.#selected.size && (e.key === "Delete" || mod)) {
          e.preventDefault();
          this.emit("delete", this.selection);
        }
        return;
      case "F2":
        if (this.selection.length === 1) {
          e.preventDefault();
          this.emit("rename", this.selection[0]);
        }
        return;
      case "a":
        if (mod) {
          e.preventDefault();
          this.#selected = new Set(this.#entries.map((x) => x.path));
          this.#renderRows();
          this.emit("selection", this.selection);
        }
        return;
      case "Escape":
        if (this.#selected.size) {
          e.stopPropagation(); // first Escape clears the selection; the next one closes the dialog
          e.preventDefault();
          this.#selected.clear();
          this.#renderRows();
          this.emit("selection", []);
        }
        return;
    }
  }

  #scrollIntoView(index) {
    const top = index * ROW_HEIGHT;
    const vp = this.viewport;
    if (top < vp.scrollTop) vp.scrollTop = top;
    else if (top + ROW_HEIGHT > vp.scrollTop + vp.clientHeight) vp.scrollTop = top + ROW_HEIGHT - vp.clientHeight;
  }
}
