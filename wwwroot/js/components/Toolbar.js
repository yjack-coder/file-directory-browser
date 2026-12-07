import { h, debounce, Emitter } from "../core/dom.js";

const SEARCH_HELP = [
  "Search below the current folder.",
  "report — name contains",
  '"two words" — exact phrase',
  "*.csv  data_??.txt — wildcards",
  "ext:pdf,png   type:folder",
  "size>10mb   modified>2026-01-01",
].join("\n");

/**
 * Search box plus action buttons. The buttons that need a selection are enabled/disabled
 * by setSelection(). Events: "search" (q), "action" (name).
 */
export class Toolbar extends Emitter {
  #emitSearch;

  constructor() {
    super();
    this.input = h("input", {
      type: "search",
      class: "search",
      placeholder: "Search…  (try  *.csv  or  ext:png size>40kb)",
      title: SEARCH_HELP,
      "aria-label": "Search files and folders",
      spellcheck: "false",
      autocomplete: "off",
      oninput: () => this.#emitSearch(),
      onkeydown: (e) => {
        if (e.key === "Enter") this.#emitSearch.flush();
        if (e.key === "Escape" && this.input.value) {
          e.preventDefault();
          e.stopPropagation();
          this.input.value = "";
          this.#emitSearch.flush();
        }
      },
    });

    // Search 250 ms after the last keystroke, not on every key.
    this.#emitSearch = debounce(() => this.emit("search", this.input.value.trim()), 250);

    const button = (action, label, title, opts = {}) =>
      h("button", { class: "btn", title, dataset: { action }, onclick: () => this.emit("action", action), ...opts }, label);

    this.selectionButtons = [
      button("download", "⬇ Download", "Download the selection (folders as .zip)"),
      button("rename", "✎ Rename", "Rename (F2)"),
      button("copy", "⧉ Copy to…", "Copy the selection to another folder"),
      button("move", "➜ Move to…", "Move the selection to another folder"),
      button("delete", "🗑 Delete", "Delete the selection (Delete key)", { class: "btn danger" }),
    ];

    this.el = h("div", { class: "toolbar" },
      h("div", { class: "toolbar-row" },
        button("up", "↑", "Up one folder (Alt+↑)", { class: "btn icon-btn", "aria-label": "Up one folder" }),
        button("refresh", "↻", "Refresh", { class: "btn icon-btn", "aria-label": "Refresh" }),
        this.input,
        button("newFolder", "＋ Folder", "New folder"),
        button("upload", "⬆ Upload", "Upload files (or drop them on the list)", { class: "btn primary" })),
      h("div", { class: "toolbar-row selection-actions" }, this.selectionButtons));
    this.setSelection([]);
  }

  /** Called by the app when the URL changes, so Back/Forward also update the box. */
  setQuery(q) {
    // Do not overwrite what the user is typing right now.
    if (document.activeElement !== this.input || !q) this.input.value = q;
  }

  setSelection(entries) {
    const n = entries.length;
    for (const b of this.selectionButtons) {
      const action = b.dataset.action;
      b.disabled = n === 0 || (action === "rename" && n !== 1);
    }
  }

  focusSearch() {
    this.input.focus();
    this.input.select();
  }
}
