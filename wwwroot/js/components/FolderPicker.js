// "Move to…" / "Copy to…" destination chooser. It browses with the same /api/browse endpoint
// as the main view, showing folders only.

import { h, render } from "../core/dom.js";
import { baseName, parentPath } from "../core/format.js";
import { cancelButton } from "./Modal.js";

/** Resolves to the chosen folder path, or null if cancelled. */
export function pickFolder(api, { title, startPath = "/", exclude = [] }) {
  return new Promise((resolve) => {
    let current = startPath;
    let result = null;
    const excluded = new Set(exclude);

    const crumb = h("div", { class: "picker-path" });
    const list = h("ul", { class: "picker-list", role: "listbox" });
    const choose = h("button", { class: "btn primary", value: "ok" }, "Choose");
    const error = h("p", { class: "modal-error", role: "alert" });

    const load = async (path) => {
      list.setAttribute("aria-busy", "true");
      try {
        const listing = await api.browse(path);
        current = listing.path;
        error.textContent = "";
        render(crumb, h("strong", {}, current === "/" ? "Home" : current));
        const folders = listing.entries
          .filter((e) => e.isDirectory)
          .sort((a, b) => a.name.localeCompare(b.name, undefined, { numeric: true }));
        render(list,
          current !== "/" ? h("li", {}, h("button", { type: "button", class: "picker-item", onclick: () => load(parentPath(current)) }, "↑ ..")) : null,
          folders.map((f) => h("li", {},
            h("button", {
              type: "button",
              class: "picker-item",
              disabled: excluded.has(f.path), // cannot move a folder into itself
              onclick: () => load(f.path),
            }, `📁 ${f.name}`))),
          folders.length === 0 ? h("li", { class: "picker-empty" }, "No subfolders") : null);
        choose.textContent = `Choose “${baseName(current)}”`;
      } catch (err) {
        error.textContent = err.message;
      } finally {
        list.removeAttribute("aria-busy");
      }
    };

    const dialog = h("dialog", { class: "modal picker" },
      h("form", {
        method: "dialog",
        onsubmit: (e) => { result = e.submitter?.value === "ok" ? current : null; },
      },
        h("h3", {}, title),
        crumb,
        list,
        error,
        h("div", { class: "modal-buttons" },
          cancelButton(),
          choose)));
    dialog.addEventListener("close", () => {
      dialog.remove();
      resolve(result);
    });
    (document.querySelector("dialog[open].fb-dialog") ?? document.body).append(dialog);
    dialog.showModal();
    load(startPath);
  });
}
