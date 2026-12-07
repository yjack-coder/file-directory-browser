import { h } from "../core/dom.js";

/** Short messages in the corner ("Moved 3 items", errors). They disappear on their own. */
export class Toasts {
  constructor() {
    this.el = h("div", { class: "toasts", role: "status", "aria-live": "polite" });
  }

  show(text, kind = "info", ms = kind === "error" ? 6000 : 3000) {
    const toast = h("div", { class: ["toast", kind] }, text);
    this.el.append(toast);
    setTimeout(() => toast.remove(), ms);
  }
}
