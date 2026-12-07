// Entry point. The whole file browser lives in a native <dialog>, opened by a trigger button
// (bonus requirement). Whether the dialog is open is part of the URL too (open=1), so a shared
// link opens straight into the right folder.

import { UrlState } from "./core/urlState.js";
import { FileBrowserApp } from "./app.js";

const urlState = new UrlState();
const app = new FileBrowserApp(urlState);

const dialog = document.getElementById("fb-dialog");
const trigger = document.getElementById("fb-open");
dialog.querySelector(".fb-dialog-body").append(app.el);

trigger.addEventListener("click", () => urlState.update({ open: true }));
dialog.querySelector(".fb-close").addEventListener("click", () => dialog.close());
// Closing by Escape, the X button, or Back all end up here; keep the URL in step.
dialog.addEventListener("close", () => {
  if (urlState.state.open) urlState.update({ open: false });
});

function syncDialog(state) {
  if (state.open && !dialog.open) {
    dialog.showModal();
    app.start();
  } else if (!state.open && dialog.open) {
    dialog.close();
    trigger.focus();
  }
}

urlState.on("change", ({ state }) => syncDialog(state));
syncDialog(urlState.state);
