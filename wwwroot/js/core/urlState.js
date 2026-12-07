// The URL is the single source of truth for what the UI shows. Any view can be bookmarked,
// shared, reloaded, or reached with Back/Forward:
//
//   /?open=1&path=/Documents/Reports&q=*.csv&sort=size&dir=desc&preview=/Documents/Reports/a.csv
//
// Components never read location directly. They call urlState.update({...}) and re-render
// when the app hears "change". This keeps the browser history and the screen from drifting apart.

import { Emitter } from "./dom.js";

const SORT_KEYS = new Set(["name", "size", "modified", "type"]);

/** Defaults are left out of the URL so links stay short. */
const DEFAULTS = Object.freeze({ open: false, path: "/", q: "", sort: "name", dir: "asc", preview: "" });

export class UrlState extends Emitter {
  #state;

  constructor() {
    super();
    this.#state = UrlState.parse(location.search);
    window.addEventListener("popstate", () => {
      this.#state = UrlState.parse(location.search);
      this.emit("change", { state: this.#state, source: "history" });
    });
  }

  get state() {
    return this.#state;
  }

  /**
   * Merge `patch` into the state and write the URL.
   * mode "push" adds a history entry (navigation); "replace" rewrites the current one
   * (used while typing a search, so Back does not step through every keystroke).
   */
  update(patch, { mode = "push" } = {}) {
    const next = UrlState.normalize({ ...this.#state, ...patch });
    if (UrlState.serialize(next) === UrlState.serialize(this.#state)) return;
    this.#state = next;
    const url = `${location.pathname}${UrlState.serialize(next)}`;
    if (mode === "replace") history.replaceState(null, "", url);
    else history.pushState(null, "", url);
    this.emit("change", { state: next, source: "app" });
  }

  static parse(search) {
    const p = new URLSearchParams(search);
    return UrlState.normalize({
      open: p.get("open") === "1",
      path: p.get("path") ?? "/",
      q: p.get("q") ?? "",
      sort: p.get("sort") ?? DEFAULTS.sort,
      dir: p.get("dir") ?? DEFAULTS.dir,
      preview: p.get("preview") ?? "",
    });
  }

  /** Clean up anything a user may have typed into the address bar. */
  static normalize(s) {
    const path = "/" + String(s.path ?? "/").split(/[\\/]+/).filter(Boolean).join("/");
    return Object.freeze({
      open: Boolean(s.open),
      path,
      q: String(s.q ?? "").slice(0, 500),
      sort: SORT_KEYS.has(s.sort) ? s.sort : DEFAULTS.sort,
      dir: s.dir === "desc" ? "desc" : "asc",
      preview: s.preview ? "/" + String(s.preview).split(/[\\/]+/).filter(Boolean).join("/") : "",
    });
  }

  static serialize(s) {
    if (!s.open) return "";
    const p = new URLSearchParams({ open: "1" });
    for (const key of ["path", "q", "sort", "dir", "preview"]) {
      if (s[key] !== DEFAULTS[key]) p.set(key, s[key]);
    }
    // Keep "/" readable in links instead of %2F.
    return `?${p.toString().replaceAll("%2F", "/")}`;
  }
}
