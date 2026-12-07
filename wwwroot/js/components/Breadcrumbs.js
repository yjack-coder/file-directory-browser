import { h, render, Emitter } from "../core/dom.js";

const DRAG_TYPE = "application/x-filebrowser-paths";

/**
 * "Home / Documents / Reports". Each part is a real link (href with the deep-link URL),
 * so middle-click and "copy link" work; a normal click is handled in-app.
 * Parts are also drop targets: drag files from the table onto "Documents" to move them up.
 * Events: "navigate" (path), "move" ({paths, destination}).
 */
export class Breadcrumbs extends Emitter {
  constructor(linkFor) {
    super();
    this.linkFor = linkFor; // path -> href
    this.el = h("nav", { class: "breadcrumbs", "aria-label": "Folder path" });
  }

  update(path, homeName = "Home") {
    const parts = path.split("/").filter(Boolean);
    const crumbs = [{ name: homeName, path: "/" }];
    parts.forEach((name, i) => crumbs.push({ name, path: "/" + parts.slice(0, i + 1).join("/") }));

    render(this.el, crumbs.map((c, i) => {
      const last = i === crumbs.length - 1;
      const link = h("a", {
        href: this.linkFor(c.path),
        class: ["crumb", last && "current"],
        "aria-current": last ? "page" : null,
        onclick: (e) => {
          if (e.metaKey || e.ctrlKey || e.shiftKey || e.button !== 0) return; // let the browser open a tab
          e.preventDefault();
          this.emit("navigate", c.path);
        },
        ondragover: (e) => {
          if (!last && e.dataTransfer.types.includes(DRAG_TYPE)) {
            e.preventDefault();
            link.classList.add("drop-target");
          }
        },
        ondragleave: () => link.classList.remove("drop-target"),
        ondrop: (e) => {
          link.classList.remove("drop-target");
          const paths = JSON.parse(e.dataTransfer.getData(DRAG_TYPE) || "[]");
          if (paths.length) {
            e.preventDefault();
            this.emit("move", { paths, destination: c.path });
          }
        },
      }, c.name);
      return [link, last ? null : h("span", { class: "sep", "aria-hidden": "true" }, "/")];
    }));
  }
}
