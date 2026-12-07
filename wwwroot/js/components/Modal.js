// Small promise-based dialogs (ask for a name, confirm a delete). Built on the native <dialog>
// element instead of window.prompt/confirm, which block the page and cannot be styled.

import { h } from "../core/dom.js";

function open(content, { onSubmit, initialFocus }) {
  return new Promise((resolve) => {
    const dialog = h("dialog", { class: "modal" });
    const form = h("form", { method: "dialog" }, content);
    dialog.append(form);
    let result = null;
    form.addEventListener("submit", (e) => {
      const value = onSubmit(e.submitter?.value);
      if (value === undefined) {
        e.preventDefault(); // validation failed; keep the dialog open
        return;
      }
      result = value;
    });
    dialog.addEventListener("close", () => {
      dialog.remove();
      resolve(result);
    });
    // Append inside the open file-browser dialog (if any) so it stacks above it in the top layer.
    (document.querySelector("dialog[open].fb-dialog") ?? document.body).append(dialog);
    dialog.showModal();
    initialFocus?.focus();
    initialFocus?.select?.();
  });
}

/**
 * type="button" matters: pressing Enter in a form "clicks" its first submit button, and that
 * must be OK, not Cancel. Cancel just closes the dialog, which resolves with null.
 */
export function cancelButton() {
  return h("button", { type: "button", class: "btn", onclick: (e) => e.currentTarget.closest("dialog").close() }, "Cancel");
}

/** Resolves to the trimmed text, or null if cancelled. */
export function promptText(title, { value = "", label = "Name", okText = "OK", selectStem = false } = {}) {
  const input = h("input", { type: "text", value, required: true, "aria-label": label, autocomplete: "off" });
  const error = h("p", { class: "modal-error", role: "alert" });
  const content = [
    h("h3", {}, title),
    h("label", {}, label, input),
    error,
    h("div", { class: "modal-buttons" },
      cancelButton(),
      h("button", { class: "btn primary", value: "ok" }, okText)),
  ];
  const promise = open(content, {
    initialFocus: input,
    onSubmit: (button) => {
      const text = input.value.trim();
      if (/[\\/]/.test(text)) {
        error.textContent = "A name cannot contain / or \\.";
        return undefined;
      }
      return text || undefined;
    },
  });
  if (selectStem) {
    // "report.pdf": select only "report", like Finder and Explorer do.
    const dot = value.lastIndexOf(".");
    if (dot > 0) queueMicrotask(() => input.setSelectionRange(0, dot));
  }
  return promise;
}

/** Resolves to true or false. */
export function confirmAction(title, message, { okText = "OK", danger = false } = {}) {
  const ok = h("button", { class: ["btn", danger ? "danger" : "primary"], value: "ok" }, okText);
  const content = [
    h("h3", {}, title),
    h("p", { class: "modal-message" }, message),
    h("div", { class: "modal-buttons" },
      cancelButton(),
      ok),
  ];
  return open(content, { initialFocus: ok, onSubmit: (button) => button === "ok" }).then(Boolean);
}
