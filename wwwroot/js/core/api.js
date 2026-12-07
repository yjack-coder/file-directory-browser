// Thin client for the C# API. Every call returns parsed JSON or throws an ApiError with the
// server's message, so components only deal with one error shape.

export class ApiError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

export class ApiClient {
  constructor(base = "/api") {
    this.base = base;
  }

  browse(path, signal) {
    return this.#get("browse", { path }, signal);
  }

  search(path, q, signal) {
    return this.#get("search", { path, q }, signal);
  }

  entry(path) {
    return this.#get("entry", { path });
  }

  status() {
    return this.#get("status", {});
  }

  createFolder(path, name) {
    return this.#send("POST", "folders", { path, name });
  }

  rename(path, newName) {
    return this.#send("POST", "rename", { path, newName });
  }

  move(sources, destination) {
    return this.#send("POST", "move", { sources, destination });
  }

  copy(sources, destination) {
    return this.#send("POST", "copy", { sources, destination });
  }

  delete(paths) {
    const qs = new URLSearchParams();
    for (const p of paths) qs.append("path", p);
    return this.#request("DELETE", `${this.base}/entries?${qs}`);
  }

  downloadUrl(path, inline = false) {
    const qs = new URLSearchParams({ path });
    if (inline) qs.set("inline", "true");
    return `${this.base}/download?${qs}`;
  }

  /** Reads at most `maxBytes` of a file with an HTTP Range request (used for text previews). */
  async readHead(path, maxBytes, signal) {
    const res = await fetch(this.downloadUrl(path, true), {
      headers: { Range: `bytes=0-${maxBytes - 1}` },
      signal,
    });
    if (!res.ok) throw await ApiClient.#toError(res);
    const total = Number(res.headers.get("Content-Range")?.split("/")[1] ?? res.headers.get("Content-Length"));
    return { text: await res.text(), totalBytes: total, truncated: total > maxBytes };
  }

  /** Reads a whole file as text (used for GeoJSON). */
  async readText(path, signal) {
    const res = await fetch(this.downloadUrl(path, true), { signal });
    if (!res.ok) throw await ApiClient.#toError(res);
    return res.text();
  }

  /**
   * Uploads one file. Uses XMLHttpRequest because fetch() still has no upload progress events.
   * Returns { promise, abort }.
   */
  upload(folder, file, onProgress) {
    const xhr = new XMLHttpRequest();
    const promise = new Promise((resolve, reject) => {
      xhr.open("POST", `${this.base}/upload?${new URLSearchParams({ path: folder })}`);
      xhr.responseType = "json";
      xhr.upload.onprogress = (e) => e.lengthComputable && onProgress?.(e.loaded / e.total);
      xhr.onload = () => {
        if (xhr.status >= 200 && xhr.status < 300) resolve(xhr.response);
        else reject(new ApiError(xhr.status, xhr.response?.error ?? `Upload failed (${xhr.status})`));
      };
      xhr.onerror = () => reject(new ApiError(0, "Network error during upload."));
      xhr.onabort = () => reject(new DOMException("Upload cancelled", "AbortError"));
      const form = new FormData();
      form.append("file", file, file.name);
      xhr.send(form);
    });
    return { promise, abort: () => xhr.abort() };
  }

  // ------------------------------------------------------------ internals

  #get(route, params, signal) {
    const qs = new URLSearchParams();
    for (const [k, v] of Object.entries(params)) if (v != null && v !== "") qs.set(k, v);
    return this.#request("GET", `${this.base}/${route}?${qs}`, undefined, signal);
  }

  #send(method, route, body) {
    return this.#request(method, `${this.base}/${route}`, body);
  }

  async #request(method, url, body, signal) {
    let res;
    try {
      res = await fetch(url, {
        method,
        signal,
        headers: body ? { "Content-Type": "application/json" } : undefined,
        body: body ? JSON.stringify(body) : undefined,
      });
    } catch (err) {
      if (err.name === "AbortError") throw err;
      throw new ApiError(0, "Cannot reach the server.");
    }
    if (!res.ok) throw await ApiClient.#toError(res);
    return res.status === 204 ? null : res.json();
  }

  static async #toError(res) {
    try {
      const body = await res.json();
      return new ApiError(res.status, body.error ?? res.statusText);
    } catch {
      return new ApiError(res.status, res.statusText || `HTTP ${res.status}`);
    }
  }
}
