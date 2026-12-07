// Upload queue with progress bars. Files go up at most 3 at a time (parallel enough to fill the
// connection, few enough that one huge folder drop does not open hundreds of requests).
// Dropped folders are walked with the File System Entry API and recreated on the server.

import { h, render, Emitter } from "../core/dom.js";
import { formatBytes, joinPath } from "../core/format.js";

const MAX_PARALLEL = 3;

/** Events: "uploaded" ({folder}) after each file, "idle" when the queue is empty. */
export class UploadManager extends Emitter {
  #queue = [];
  #active = 0;
  #panelList;

  constructor(api) {
    super();
    this.api = api;
    this.picker = h("input", {
      type: "file",
      multiple: true,
      hidden: true,
      onchange: () => {
        this.enqueue(this.#target, [...this.picker.files].map((file) => ({ file, relativeDir: "" })));
        this.picker.value = "";
      },
    });
    this.#panelList = h("ul", { class: "upload-list" });
    this.el = h("section", { class: "upload-panel", hidden: true, "aria-label": "Uploads" },
      h("header", {},
        h("strong", {}, "Uploads"),
        h("button", { class: "btn small", onclick: () => this.#clearDone() }, "Clear finished")),
      this.#panelList,
      this.picker);
  }

  #target = "/";

  /** Opens the system file picker; files go to `folder`. */
  choose(folder) {
    this.#target = folder;
    this.picker.click();
  }

  /** Makes `zone` accept files dropped from the desktop. `getFolder()` gives the current folder. */
  attachDropZone(zone, getFolder) {
    const isFiles = (e) => e.dataTransfer?.types.includes("Files");
    zone.addEventListener("dragover", (e) => {
      if (!isFiles(e)) return;
      e.preventDefault();
      e.dataTransfer.dropEffect = "copy";
      zone.classList.add("drop-files");
    });
    zone.addEventListener("dragleave", (e) => {
      if (!zone.contains(e.relatedTarget)) zone.classList.remove("drop-files");
    });
    zone.addEventListener("drop", async (e) => {
      if (!isFiles(e)) return;
      e.preventDefault();
      zone.classList.remove("drop-files");
      // Entries must be read synchronously during the drop event, before any await.
      const entries = [...e.dataTransfer.items].map((i) => i.webkitGetAsEntry?.()).filter(Boolean);
      const files = entries.length
        ? await collectFiles(entries)
        : [...e.dataTransfer.files].map((file) => ({ file, relativeDir: "" }));
      this.enqueue(getFolder(), files);
    });
  }

  /** @param items [{file, relativeDir}] — relativeDir is the subfolder inside a dropped folder. */
  async enqueue(folder, items) {
    if (!items.length) return;
    this.el.hidden = false;
    // Create the dropped folder structure first (parents before children), then queue the files.
    const dirs = [...new Set(items.map((i) => i.relativeDir).filter(Boolean))].sort((a, b) => a.length - b.length);
    for (const dir of dirs) await this.#ensureFolder(folder, dir);

    for (const { file, relativeDir } of items) {
      const target = relativeDir ? joinPath(folder, relativeDir) : folder;
      const job = { file, target, row: null, bar: null, state: "queued", abort: null };
      job.bar = h("progress", { max: 1, value: 0 });
      job.status = h("span", { class: "upload-status" }, "queued");
      job.row = h("li", { class: "upload-item" },
        h("span", { class: "upload-name", title: file.name }, relativeDir ? `${relativeDir}/${file.name}` : file.name),
        h("span", { class: "upload-size" }, formatBytes(file.size)),
        job.bar,
        job.status,
        h("button", {
          class: "btn small",
          "aria-label": `Cancel ${file.name}`,
          onclick: () => this.#cancel(job),
        }, "✕"));
      this.#panelList.append(job.row);
      this.#queue.push(job);
    }
    this.#pump();
  }

  async #ensureFolder(base, relativeDir) {
    let parent = base;
    for (const name of relativeDir.split("/")) {
      try {
        await this.api.createFolder(parent, name);
      } catch (err) {
        if (err.status !== 409) throw err; // already exists is fine
      }
      parent = joinPath(parent, name);
    }
  }

  #pump() {
    while (this.#active < MAX_PARALLEL && this.#queue.length) {
      const job = this.#queue.shift();
      if (job.state !== "queued") continue;
      this.#start(job);
    }
    if (this.#active === 0 && this.#queue.length === 0) this.emit("idle");
  }

  async #start(job) {
    this.#active++;
    job.state = "uploading";
    job.status.textContent = "0%";
    const { promise, abort } = this.api.upload(job.target, job.file, (fraction) => {
      job.bar.value = fraction;
      job.status.textContent = `${Math.round(fraction * 100)}%`;
    });
    job.abort = abort;
    try {
      const result = await promise;
      job.state = "done";
      job.bar.value = 1;
      const savedAs = result.saved?.[0]?.name;
      job.status.textContent = savedAs && savedAs !== job.file.name ? `done (saved as ${savedAs})` : "done";
      job.row.classList.add("done");
      this.emit("uploaded", { folder: job.target });
    } catch (err) {
      job.state = err.name === "AbortError" ? "cancelled" : "failed";
      job.status.textContent = job.state === "cancelled" ? "cancelled" : err.message;
      job.row.classList.add(job.state);
    } finally {
      this.#active--;
      this.#pump();
    }
  }

  #cancel(job) {
    if (job.state === "uploading") job.abort?.();
    else if (job.state === "queued") {
      job.state = "cancelled";
      job.status.textContent = "cancelled";
      job.row.classList.add("cancelled");
    }
  }

  #clearDone() {
    for (const li of [...this.#panelList.children]) {
      if (li.matches(".done, .failed, .cancelled")) li.remove();
    }
    if (!this.#panelList.children.length) this.el.hidden = true;
  }
}

/** Walks dropped FileSystemEntry objects into [{file, relativeDir}], recursing into folders. */
async function collectFiles(entries) {
  const out = [];
  const walk = async (entry, dir) => {
    if (entry.isFile) {
      const file = await new Promise((res, rej) => entry.file(res, rej));
      out.push({ file, relativeDir: dir });
    } else if (entry.isDirectory) {
      const reader = entry.createReader();
      const sub = dir ? `${dir}/${entry.name}` : entry.name;
      // readEntries returns results in batches (100 in Chrome); keep reading until it returns none.
      for (;;) {
        const batch = await new Promise((res, rej) => reader.readEntries(res, rej));
        if (!batch.length) break;
        for (const child of batch) await walk(child, sub);
      }
    }
  };
  for (const entry of entries) await walk(entry, "");
  return out;
}
