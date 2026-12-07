// A small GeoJSON viewer drawn on <canvas> with no map library: projection, pan, zoom and
// hit-testing are all here. MapLarge works with geospatial data, and this connects the file
// browser to my own earlier project (river/lake classification from shape).
//
// Colouring: if features have a "label" property (e.g. river / lake) it picks the colour;
// features whose "correct" property is false (the model got them wrong) get a red outline.

import { h, render } from "../core/dom.js";

const COLORS = ["#2f7ed8", "#e8a23b", "#4caf7a", "#9b6ad6", "#d9534f", "#5bc0de"];
const MISS_COLOR = "#d62728";
const MAX_FEATURES = 20000;

export class GeoJsonView {
  #features = [];   // [{ rings: [[[x,y]...]...], kind, props, bbox }]
  #bbox = null;     // projected bounds of everything
  #view = { scale: 1, x: 0, y: 0 }; // screen = world * scale + (x, y)
  #colorOf = () => COLORS[0];
  #hover = null;
  #frame = 0;
  #drag = null;

  constructor() {
    this.canvas = h("canvas", { class: "geo-canvas", tabindex: 0, "aria-label": "GeoJSON map preview" });
    this.legend = h("div", { class: "geo-legend" });
    this.tooltip = h("div", { class: "geo-tooltip", hidden: true });
    this.el = h("div", { class: "geo-view" },
      this.canvas, this.legend, this.tooltip,
      h("button", { class: "btn small geo-reset", onclick: () => this.fit() }, "Reset view"));

    this.canvas.addEventListener("wheel", (e) => this.#onWheel(e), { passive: false });
    this.canvas.addEventListener("pointerdown", (e) => this.#onPointerDown(e));
    this.canvas.addEventListener("pointermove", (e) => this.#onPointerMove(e));
    this.canvas.addEventListener("pointerup", () => { this.#drag = null; });
    this.canvas.addEventListener("pointerleave", () => { this.#hover = null; this.tooltip.hidden = true; this.#draw(); });
    this.canvas.addEventListener("dblclick", () => this.fit());
    new ResizeObserver(() => this.#resize()).observe(this.canvas);
  }

  /** Parses GeoJSON text. Throws a readable error for invalid input. */
  load(text) {
    let data;
    try {
      data = JSON.parse(text);
    } catch {
      throw new Error("The file is not valid JSON.");
    }
    const features = data.type === "FeatureCollection" ? data.features
      : data.type === "Feature" ? [data]
      : data.type ? [{ type: "Feature", geometry: data, properties: {} }]
      : null;
    if (!Array.isArray(features)) throw new Error("No GeoJSON features found.");

    this.#features = [];
    refCos = null; // new file, new reference latitude
    for (const f of features.slice(0, MAX_FEATURES)) {
      const shape = project(f.geometry);
      if (shape) this.#features.push({ ...shape, props: f.properties ?? {} });
    }
    if (!this.#features.length) throw new Error("The GeoJSON has no drawable geometry.");
    this.#bbox = this.#features.reduce((b, f) => union(b, f.bbox), null);
    this.#setupColors();
    this.fit();
    return { count: features.length, drawn: this.#features.length, name: data.name };
  }

  fit() {
    const { width, height } = this.#cssSize();
    const [x0, y0, x1, y1] = this.#bbox;
    const pad = 16;
    const scale = Math.min((width - 2 * pad) / Math.max(x1 - x0, 1e-9), (height - 2 * pad) / Math.max(y1 - y0, 1e-9));
    this.#view = {
      scale,
      x: (width - (x1 - x0) * scale) / 2 - x0 * scale,
      y: (height - (y1 - y0) * scale) / 2 - y0 * scale,
    };
    this.#draw();
  }

  // ------------------------------------------------------------ drawing

  #setupColors() {
    const labels = [...new Set(this.#features.map((f) => f.props.label).filter((v) => v != null))];
    const colorMap = new Map(labels.map((l, i) => [l, COLORS[i % COLORS.length]]));
    this.#colorOf = (f) => colorMap.get(f.props.label) ?? COLORS[0];
    const misses = this.#features.filter((f) => f.props.correct === false).length;
    render(this.legend,
      labels.map((l) => h("span", { class: "geo-key" }, h("i", { style: { background: colorMap.get(l) } }), String(l))),
      misses ? h("span", { class: "geo-key" }, h("i", { class: "miss", style: { borderColor: MISS_COLOR } }), `model wrong (${misses})`) : null,
      h("span", { class: "geo-hint" }, "scroll = zoom · drag = pan · double-click = fit"));
  }

  #draw() {
    if (this.#frame) return;
    this.#frame = requestAnimationFrame(() => {
      this.#frame = 0;
      this.#paint();
    });
  }

  #paint() {
    const ctx = this.canvas.getContext("2d");
    const dpr = window.devicePixelRatio || 1;
    const { scale, x, y } = this.#view;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, this.canvas.width, this.canvas.height);
    const { width, height } = this.#cssSize();
    const visible = [(-x) / scale, (-y) / scale, (width - x) / scale, (height - y) / scale];

    for (const f of this.#features) {
      if (!intersects(f.bbox, visible)) continue; // cheap culling when zoomed in
      const path = this.#path(f);
      const color = this.#colorOf(f);
      if (f.kind === "polygon") {
        ctx.fillStyle = color + "b0";
        ctx.fill(path, "evenodd"); // evenodd keeps islands (holes) empty
      }
      ctx.lineWidth = f.kind === "line" ? 2 : 0.8;
      ctx.strokeStyle = color;
      ctx.stroke(path);
      if (f.props.correct === false) {
        ctx.lineWidth = 2.5;
        ctx.strokeStyle = MISS_COLOR;
        ctx.stroke(path);
      }
    }
    if (this.#hover) {
      // A tinted fill plus a thin outline; a thick stroke turns a detailed shoreline into a blob.
      const path = this.#path(this.#hover);
      if (this.#hover.kind === "polygon") {
        ctx.fillStyle = "rgba(36, 99, 235, 0.35)";
        ctx.fill(path, "evenodd");
      }
      ctx.lineWidth = 1.5;
      ctx.strokeStyle = "#1747b8";
      ctx.stroke(path);
    }
  }

  #path(f) {
    const { scale, x, y } = this.#view;
    const p = new Path2D();
    if (f.kind === "point") {
      for (const [[px, py]] of f.rings) {
        p.moveTo(px * scale + x + 4, py * scale + y);
        p.arc(px * scale + x, py * scale + y, 4, 0, Math.PI * 2);
      }
      return p;
    }
    for (const ring of f.rings) {
      ring.forEach(([px, py], i) => {
        const sx = px * scale + x;
        const sy = py * scale + y;
        if (i === 0) p.moveTo(sx, sy);
        else p.lineTo(sx, sy);
      });
      if (f.kind === "polygon") p.closePath();
    }
    return p;
  }

  // ------------------------------------------------------------ interaction

  #onWheel(e) {
    e.preventDefault();
    const factor = Math.exp(-e.deltaY * 0.0015);
    const { left, top } = this.canvas.getBoundingClientRect();
    const mx = e.clientX - left;
    const my = e.clientY - top;
    const v = this.#view;
    // Zoom around the mouse: keep the world point under the cursor fixed.
    this.#view = { scale: v.scale * factor, x: mx - (mx - v.x) * factor, y: my - (my - v.y) * factor };
    this.#draw();
  }

  #onPointerDown(e) {
    this.canvas.setPointerCapture(e.pointerId);
    this.#drag = { x: e.clientX, y: e.clientY, vx: this.#view.x, vy: this.#view.y };
  }

  #onPointerMove(e) {
    if (this.#drag) {
      this.#view = { ...this.#view, x: this.#drag.vx + e.clientX - this.#drag.x, y: this.#drag.vy + e.clientY - this.#drag.y };
      this.tooltip.hidden = true;
      this.#draw();
      return;
    }
    const { left, top } = this.canvas.getBoundingClientRect();
    const hit = this.#hitTest(e.clientX - left, e.clientY - top);
    if (hit !== this.#hover) {
      this.#hover = hit;
      this.#draw();
    }
    if (hit) {
      render(this.tooltip, Object.entries(hit.props).slice(0, 10).map(([k, v]) =>
        h("div", {}, h("b", {}, k), " ", typeof v === "object" ? JSON.stringify(v) : String(v))));
      this.tooltip.hidden = false;
      this.tooltip.style.left = `${e.clientX - left + 12}px`;
      this.tooltip.style.top = `${e.clientY - top + 12}px`;
    } else {
      this.tooltip.hidden = true;
    }
  }

  /** Topmost feature under the cursor: bounding-box filter first, then the exact path test. */
  #hitTest(sx, sy) {
    const ctx = this.canvas.getContext("2d");
    const dpr = window.devicePixelRatio || 1;
    const { scale, x, y } = this.#view;
    const wx = (sx - x) / scale;
    const wy = (sy - y) / scale;
    const tol = 4 / scale;
    ctx.save();
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.lineWidth = 6;
    try {
      for (let i = this.#features.length - 1; i >= 0; i--) {
        const f = this.#features[i];
        const [x0, y0, x1, y1] = f.bbox;
        if (wx < x0 - tol || wx > x1 + tol || wy < y0 - tol || wy > y1 + tol) continue;
        const path = this.#path(f);
        // isPointInPath takes canvas pixels (the path itself is scaled by the dpr transform).
        const px = sx * dpr, py = sy * dpr;
        if ((f.kind === "polygon" && ctx.isPointInPath(path, px, py, "evenodd")) || ctx.isPointInStroke(path, px, py)) {
          return f;
        }
      }
      return null;
    } finally {
      ctx.restore();
    }
  }

  #cssSize() {
    return { width: this.canvas.clientWidth || 600, height: this.canvas.clientHeight || 400 };
  }

  #resize() {
    const dpr = window.devicePixelRatio || 1;
    const { width, height } = this.#cssSize();
    this.canvas.width = Math.round(width * dpr);
    this.canvas.height = Math.round(height * dpr);
    if (this.#bbox) this.fit();
  }
}

// ------------------------------------------------------------ geometry helpers

/**
 * Equirectangular projection with the x axis scaled by cos(mid-latitude), so shapes are not
 * stretched sideways away from the equator. Y is flipped because canvas y grows downward.
 * Good enough for previewing a region; not meant for whole-globe accuracy.
 */
let refCos = null;

function project(geometry) {
  if (!geometry) return null;
  const { type, coordinates } = geometry;
  const polygons = type === "Polygon" ? [coordinates] : type === "MultiPolygon" ? coordinates : null;
  const lines = type === "LineString" ? [coordinates] : type === "MultiLineString" ? coordinates : null;
  const points = type === "Point" ? [coordinates] : type === "MultiPoint" ? coordinates : null;

  if (refCos === null) {
    const first = (polygons?.[0]?.[0]?.[0]) ?? (lines?.[0]?.[0]) ?? (points?.[0]);
    refCos = first ? Math.cos((first[1] * Math.PI) / 180) : 1;
  }
  const pt = ([lon, lat]) => [lon * refCos, -lat];

  let rings;
  let kind;
  if (polygons) { rings = polygons.flat(1).map((r) => r.map(pt)); kind = "polygon"; }
  else if (lines) { rings = lines.map((l) => l.map(pt)); kind = "line"; }
  else if (points) { rings = points.map((p) => [pt(p)]); kind = "point"; }
  else return null; // GeometryCollection and others are skipped in this preview

  let bbox = null;
  for (const ring of rings) for (const [x, y] of ring) bbox = union(bbox, [x, y, x, y]);
  return bbox ? { rings, kind, bbox } : null;
}

function union(a, b) {
  if (!a) return [...b];
  return [Math.min(a[0], b[0]), Math.min(a[1], b[1]), Math.max(a[2], b[2]), Math.max(a[3], b[3])];
}

function intersects(a, b) {
  return a[0] <= b[2] && a[2] >= b[0] && a[1] <= b[3] && a[3] >= b[1];
}
