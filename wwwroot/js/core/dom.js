// Tiny DOM helpers. All text goes in through textContent / attributes, never innerHTML,
// so a file named "<img onerror=...>" is shown as text and cannot run script.

/**
 * h("button", { class: "btn", onclick: fn, title: "Up" }, "Up", childNode)
 * Attributes starting with "on" become event listeners; `dataset` and `style` objects are merged;
 * boolean true sets an empty attribute; false/null/undefined skips it. Children may be nested arrays.
 */
export function h(tag, attrs = {}, ...children) {
  const el = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs ?? {})) {
    if (value === false || value == null) continue;
    if (key.startsWith("on") && typeof value === "function") {
      el.addEventListener(key.slice(2).toLowerCase(), value);
    } else if (key === "dataset") {
      Object.assign(el.dataset, value);
    } else if (key === "style" && typeof value === "object") {
      Object.assign(el.style, value);
    } else if (key === "class") {
      el.className = Array.isArray(value) ? value.filter(Boolean).join(" ") : value;
    } else if (key in el && typeof value !== "string") {
      el[key] = value; // properties such as checked, value, disabled
    } else {
      el.setAttribute(key, value === true ? "" : String(value));
    }
  }
  append(el, children);
  return el;
}

function append(parent, children) {
  for (const child of children) {
    if (child == null || child === false) continue;
    if (Array.isArray(child)) append(parent, child);
    else parent.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
}

/** Replace all children of `el`. */
export function render(el, ...children) {
  el.replaceChildren();
  append(el, children);
  return el;
}

/** Call `fn` only after `ms` of quiet. The returned function has .cancel() and .flush(). */
export function debounce(fn, ms) {
  let timer = 0;
  let lastArgs = [];
  const debounced = (...args) => {
    lastArgs = args;
    clearTimeout(timer);
    timer = setTimeout(() => fn(...lastArgs), ms);
  };
  debounced.cancel = () => clearTimeout(timer);
  debounced.flush = () => { clearTimeout(timer); fn(...lastArgs); };
  return debounced;
}

/** Minimal publish/subscribe used by the components to talk to the app without knowing about each other. */
export class Emitter {
  #handlers = new Map();

  on(event, handler) {
    if (!this.#handlers.has(event)) this.#handlers.set(event, new Set());
    this.#handlers.get(event).add(handler);
    return () => this.#handlers.get(event)?.delete(handler);
  }

  emit(event, payload) {
    for (const handler of this.#handlers.get(event) ?? []) handler(payload);
  }
}
