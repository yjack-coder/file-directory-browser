// FileBrowserApp: the controller. It owns no state of its own that the URL does not also hold.
// Flow: user action -> urlState.update() -> "change" event -> #sync() -> fetch -> components render.
// Because Back/Forward and a pasted link go through the same #sync(), they always produce the
// same screen as clicking did.

import { h } from "./core/dom.js";
import { ApiClient } from "./core/api.js";
import { UrlState } from "./core/urlState.js";
import { plural, parentPath, baseName } from "./core/format.js";
import { Breadcrumbs } from "./components/Breadcrumbs.js";
import { Toolbar } from "./components/Toolbar.js";
import { FileTable } from "./components/FileTable.js";
import { StatusBar } from "./components/StatusBar.js";
import { PreviewPane } from "./components/PreviewPane.js";
import { UploadManager } from "./components/UploadManager.js";
import { promptText, confirmAction } from "./components/Modal.js";
import { pickFolder } from "./components/FolderPicker.js";
import { Toasts } from "./components/Toasts.js";

export class FileBrowserApp {
  #loaded = { key: null, data: null }; // last fetched view; key = path + query
  #loadController = null;
  #homeName = "Home";
  #shown = null; // the state that is on screen now

  constructor(urlState, api = new ApiClient()) {
    this.url = urlState;
    this.api = api;

    this.toolbar = new Toolbar();
    this.breadcrumbs = new Breadcrumbs((path) => this.#href({ path, q: "", preview: "" }));
    this.table = new FileTable();
    this.status = new StatusBar();
    this.preview = new PreviewPane(api);
    this.uploads = new UploadManager(api);
    this.toasts = new Toasts();

    this.el = h("div", { class: "file-browser", onkeydown: (e) => this.#onKey(e) },
      this.toolbar.el,
      this.breadcrumbs.el,
      h("div", { class: "fb-main" }, this.table.el, this.preview.el),
      this.uploads.el,
      this.status.el,
      this.toasts.el);

    this.#wire();
    this.url.on("change", ({ state }) => this.#sync(state));
    this.api.status().then((s) => {
      this.#homeName = s.home || "Home";
      this.breadcrumbs.update(this.url.state.path, this.#homeName);
    }).catch(() => {});
  }

  /** Called when the dialog opens. */
  start() {
    this.#sync(this.url.state);
    this.table.focus();
  }

  // ------------------------------------------------------------ wiring

  #wire() {
    this.toolbar.on("search", (q) => {
      const wasSearching = this.url.state.q !== "";
      // Entering or leaving search mode is a step in history; refining a query is not.
      this.url.update({ q, preview: "" }, { mode: wasSearching && q !== "" ? "replace" : "push" });
    });
    this.toolbar.on("action", (name) => this.#runAction(name));

    this.breadcrumbs.on("navigate", (path) => this.navigate(path));
    this.breadcrumbs.on("move", ({ paths, destination }) => this.#transfer("move", paths, destination));

    this.table.on("open", (entry) => this.open(entry));
    this.table.on("sort", ({ sort, dir }) => this.url.update({ sort, dir }, { mode: "replace" }));
    this.table.on("selection", (entries) => {
      this.toolbar.setSelection(entries);
      if (this.#loaded.data) this.#renderStatus(entries);
    });
    this.table.on("delete", (entries) => this.#delete(entries));
    this.table.on("rename", (entry) => this.#rename(entry));
    this.table.on("move", ({ paths, destination }) => this.#transfer("move", paths, destination));

    this.preview.on("close", () => this.url.update({ preview: "" }));

    this.uploads.attachDropZone(this.table.el, () => this.url.state.path);
    this.uploads.on("uploaded", ({ folder }) => this.#refreshIfShowing(folder));
  }

  navigate(path) {
    this.url.update({ path, q: "", preview: "" });
  }

  open(entry) {
    if (entry.isDirectory) this.navigate(entry.path);
    else this.url.update({ preview: entry.path });
  }

  #href(patch) {
    return `${location.pathname}${UrlState.serialize({ ...this.url.state, ...patch, open: true })}`;
  }

  // ------------------------------------------------------------ state -> screen

  async #sync(state) {
    if (!state.open) return;
    const prev = this.#shown;
    this.#shown = state;
    const key = `${state.path}\n${state.q}`;

    if (key !== this.#loaded.key) {
      await this.#load(state, key);
    } else if (!prev || prev.sort !== state.sort || prev.dir !== state.dir) {
      this.#renderTable(state); // re-sort in memory, no request
    }
    this.toolbar.setQuery(state.q);
    this.breadcrumbs.update(state.path, this.#homeName);
    this.#syncPreview(state);
  }

  async #load(state, key) {
    this.#loadController?.abort(); // a newer navigation wins; the old response is dropped
    const controller = (this.#loadController = new AbortController());
    this.status.message(state.q ? "Searching…" : "Loading…");
    this.el.classList.add("loading");
    try {
      const data = state.q
        ? await this.api.search(state.path, state.q, controller.signal)
        : await this.api.browse(state.path, controller.signal);
      this.#loaded = { key, data };
      this.#renderTable(state);
    } catch (err) {
      if (err.name === "AbortError") return;
      this.#loaded = { key: null, data: null };
      this.table.setData([], { sort: state.sort, dir: state.dir, emptyText: err.message });
      this.status.message(err.status === 404 ? "Not found." : "Error.");
      if (err.status === 404 && state.path !== "/" && !state.q) {
        this.toasts.show(`${err.message} Showing the parent folder instead.`, "error");
        this.url.update({ path: parentPath(state.path), preview: "" }, { mode: "replace" });
      } else {
        this.toasts.show(err.message, "error");
      }
    } finally {
      if (this.#loadController === controller) this.el.classList.remove("loading");
    }
  }

  #renderTable(state) {
    const data = this.#loaded.data;
    if (!data) return;
    const searching = Boolean(state.q);
    const entries = searching ? data.results : data.entries;
    this.table.setData(entries, {
      sort: state.sort,
      dir: state.dir,
      showLocation: searching,
      emptyText: searching ? `No matches for “${state.q}” in ${baseName(state.path)}.` : "This folder is empty. Drop files here to upload.",
    });
    this.#renderStatus(this.table.selection);
  }

  #renderStatus(selection) {
    const data = this.#loaded.data;
    const searching = "results" in data;
    this.status.update(data.summary, { selection, search: searching ? data : null });
  }

  #syncPreview(state) {
    if (!state.preview) {
      this.preview.hide();
      return;
    }
    const entries = this.#loaded.data?.entries ?? this.#loaded.data?.results ?? [];
    const known = entries.find((e) => e.path === state.preview);
    if (known) {
      this.table.select([known.path]);
      this.preview.show(known);
    } else {
      // Deep link to a file that is not in the current list (e.g. shared link): ask the server.
      this.api.entry(state.preview)
        .then((entry) => this.preview.show(entry))
        .catch((err) => {
          this.toasts.show(err.message, "error");
          this.url.update({ preview: "" }, { mode: "replace" });
        });
    }
  }

  #refreshIfShowing(folder) {
    const s = this.url.state;
    if (s.q || s.path === folder || parentPath(folder) === s.path) this.#reload();
  }

  #reload() {
    this.#loaded.key = null;
    this.#sync(this.url.state);
  }

  // ------------------------------------------------------------ actions

  async #runAction(name) {
    const s = this.url.state;
    const selection = this.table.selection;
    try {
      switch (name) {
        case "up": if (s.path !== "/") this.navigate(parentPath(s.path)); break;
        case "refresh": this.#reload(); break;
        case "upload": this.uploads.choose(s.path); break;
        case "newFolder": await this.#newFolder(); break;
        case "download": this.#download(selection); break;
        case "rename": if (selection.length === 1) await this.#rename(selection[0]); break;
        case "delete": await this.#delete(selection); break;
        case "copy":
        case "move": {
          const dest = await pickFolder(this.api, {
            title: `${name === "copy" ? "Copy" : "Move"} ${plural(selection.length, "item")} to…`,
            startPath: s.path,
            exclude: name === "move" ? selection.filter((e) => e.isDirectory).map((e) => e.path) : [],
          });
          if (dest != null) await this.#transfer(name, selection.map((e) => e.path), dest);
          break;
        }
      }
    } catch (err) {
      this.toasts.show(err.message, "error");
    }
  }

  async #newFolder() {
    const name = await promptText("New folder", { value: "New folder", okText: "Create" });
    if (!name) return;
    const created = await this.api.createFolder(this.url.state.path, name);
    await this.#afterChange(`Created “${created.name}”.`, [created.path]);
  }

  async #rename(entry) {
    const newName = await promptText(`Rename “${entry.name}”`, { value: entry.name, okText: "Rename", selectStem: !entry.isDirectory });
    if (!newName || newName === entry.name) return;
    try {
      const renamed = await this.api.rename(entry.path, newName);
      const preview = this.url.state.preview === entry.path ? renamed.path : this.url.state.preview;
      if (preview !== this.url.state.preview) this.url.update({ preview }, { mode: "replace" });
      await this.#afterChange(`Renamed to “${renamed.name}”.`, [renamed.path]);
    } catch (err) {
      this.toasts.show(err.message, "error");
    }
  }

  async #delete(entries) {
    if (!entries.length) return;
    const what = entries.length === 1 ? `“${entries[0].name}”` : plural(entries.length, "item");
    const hasFolder = entries.some((e) => e.isDirectory);
    const ok = await confirmAction(`Delete ${what}?`,
      hasFolder ? "Folders are deleted with everything inside them. This cannot be undone." : "This cannot be undone.",
      { okText: "Delete", danger: true });
    if (!ok) return;
    try {
      const { deleted } = await this.api.delete(entries.map((e) => e.path));
      if (entries.some((e) => e.path === this.url.state.preview)) this.url.update({ preview: "" }, { mode: "replace" });
      await this.#afterChange(`Deleted ${plural(deleted, "item")}.`);
    } catch (err) {
      this.toasts.show(err.message, "error");
    }
  }

  async #transfer(kind, paths, destination) {
    try {
      const { items } = kind === "copy"
        ? await this.api.copy(paths, destination)
        : await this.api.move(paths, destination);
      const verb = kind === "copy" ? "Copied" : "Moved";
      await this.#afterChange(`${verb} ${plural(items.length, "item")} to ${destination === "/" ? this.#homeName : baseName(destination)}.`,
        destination === this.url.state.path ? items.map((i) => i.path) : []);
    } catch (err) {
      this.toasts.show(err.message, "error");
    }
  }

  #download(entries) {
    // One <a download> click per item; folders arrive as .zip files streamed by the server.
    for (const e of entries) {
      const a = h("a", { href: this.api.downloadUrl(e.path), download: e.isDirectory ? `${e.name}.zip` : e.name, hidden: true });
      document.body.append(a);
      a.click();
      a.remove();
    }
  }

  async #afterChange(message, selectPaths = []) {
    this.toasts.show(message, "ok");
    this.#loaded.key = null;
    await this.#sync(this.url.state);
    if (selectPaths.length) this.table.select(selectPaths);
    this.table.focus(); // so F2 / Delete / arrows work right after a toolbar action
  }

  #onKey(e) {
    if (e.target instanceof HTMLInputElement) return;
    if (e.key === "/" || ((e.metaKey || e.ctrlKey) && e.key === "f")) {
      e.preventDefault();
      this.toolbar.focusSearch();
    } else if (e.altKey && e.key === "ArrowUp") {
      e.preventDefault();
      this.#runAction("up");
    } else if (e.key === "Backspace" && !e.metaKey && !e.ctrlKey && this.table.selection.length === 0) {
      e.preventDefault();
      this.#runAction("up");
    }
  }
}
