const UNITS = ["B", "KB", "MB", "GB", "TB"];

/** 1536 -> "1.5 KB". Powers of 1024, the same convention the search filter (size>1mb) uses. */
export function formatBytes(bytes) {
  if (bytes == null) return "—";
  if (bytes < 1024) return `${bytes} B`;
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < UNITS.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${value.toFixed(value < 10 ? 1 : 0)} ${UNITS[unit]}`;
}

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });

export function formatDate(iso) {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? "" : dateFormat.format(d);
}

/** plural(3, "file") -> "3 files" */
export function plural(n, word) {
  return `${n.toLocaleString()} ${word}${n === 1 ? "" : "s"}`;
}

/** Last segment of a virtual path: "/a/b.txt" -> "b.txt", "/" -> "Home". */
export function baseName(path) {
  if (!path || path === "/") return "Home";
  return path.slice(path.lastIndexOf("/") + 1);
}

export function parentPath(path) {
  const i = path.lastIndexOf("/");
  return i <= 0 ? "/" : path.slice(0, i);
}

export function joinPath(folder, name) {
  return folder === "/" ? `/${name}` : `${folder}/${name}`;
}

/** Small set of icons by extension; text glyphs keep the app free of image assets. */
const ICONS = {
  folder: "📁",
  png: "🖼️", jpg: "🖼️", jpeg: "🖼️", gif: "🖼️", webp: "🖼️", bmp: "🖼️", svg: "🖼️",
  geojson: "🗺️", json: "🧾", csv: "📊", tsv: "📊", xlsx: "📊",
  txt: "📄", md: "📝", log: "📜", pdf: "📕",
  js: "📜", ts: "📜", cs: "📜", py: "📜", html: "🌐", css: "🎨",
  zip: "🗜️", gz: "🗜️", mp4: "🎞️", mp3: "🎵", wav: "🎵",
};

export function iconFor(entry) {
  if (entry.isDirectory) return ICONS.folder;
  return ICONS[entry.extension] ?? "📄";
}
