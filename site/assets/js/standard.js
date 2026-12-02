// OS-aware download, menu section marking, hero view switcher, the Ctrl+B jump demo, and the FXML controller sync demo.
function detectOs() {
  const p = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || navigator.userAgent || "";
  if (/win/i.test(p)) return "windows";
  if (/mac|iphone|ipad/i.test(p)) return "macos";
  return "linux";
}
const reduced = () => window.matchMedia("(prefers-reduced-motion: reduce)").matches;

// Browsers without scroll-driven animations get the same reveals from an IntersectionObserver.
(function scrollRevealFallback() {
  const html = document.documentElement;
  if (reduced() || html.classList.contains("still") || (window.CSS && CSS.supports("animation-timeline: view()"))) return;
  if (!("IntersectionObserver" in window)) return;
  html.classList.add("io");
  const start = () => {
    const io = new IntersectionObserver((entries) => entries.forEach((e) => {
      if (e.isIntersecting) { e.target.classList.add("in"); io.unobserve(e.target); }
    }), { rootMargin: "0px 0px -12% 0px", threshold: 0.12 });
    document.querySelectorAll(".rise, .stack, .tilt, .draw-scroll, .open-band").forEach((el) => io.observe(el));
  };
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start); else start();
})();

// Section reveals play once per part as it enters (html.rv-on comes from <head>). A heading inside .rv-mask sits
// translated out of its mask, where the observer would never see it, so the mask is watched in its place.
(function sectionReveals() {
  if (!document.documentElement.classList.contains("rv-on")) return;
  const start = () => {
    const parts = new Map();
    const io = new IntersectionObserver((entries) => entries.forEach((e) => {
      if (!e.isIntersecting) return;
      io.unobserve(e.target);
      parts.get(e.target).forEach((el) => el.classList.add("in"));
    }), { rootMargin: "0px 0px -12% 0px" });
    document.querySelectorAll(".reveal .rv, .reveal .rv-ridge").forEach((el) => {
      const watched = el.closest(".rv-mask") || el;
      if (!parts.has(watched)) { parts.set(watched, []); io.observe(watched); }
      parts.get(watched).push(el);
    });
  };
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start); else start();
})();

// The menu marks the section under a line a third of the way down the window. Sections nest (Code insight sits inside
// Features), so the innermost one holding the line wins; between sections, or in the hero, nothing is marked.
(function menuMarksTheSection() {
  const start = () => {
    const links = [...document.querySelectorAll('header nav a[href^="#"]')]
      .map((a) => ({ a, target: document.getElementById(a.getAttribute("href").slice(1)) }))
      .filter((l) => l.target);
    if (!links.length) return;
    const header = document.querySelector(".site-header");
    let queued = false;
    const mark = () => {
      queued = false;
      const line = (header ? header.offsetHeight : 0) + window.innerHeight * 0.3;
      let current = null;
      let smallest = Infinity;
      for (const l of links) {
        const r = l.target.getBoundingClientRect();
        if (r.top <= line && r.bottom > line && r.height < smallest) { current = l; smallest = r.height; }
      }
      for (const l of links) {
        if (l === current) l.a.setAttribute("aria-current", "location"); else l.a.removeAttribute("aria-current");
      }
    };
    const queue = () => { if (!queued) { queued = true; requestAnimationFrame(mark); } };
    window.addEventListener("scroll", queue, { passive: true });
    window.addEventListener("resize", queue);
    mark();
  };
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start); else start();
})();

document.addEventListener("alpine:init", () => {
  window.Alpine.data("standard", (downloads, views, imgBase) => ({
    downloads,
    views,
    imgBase,
    os: detectOs(),
    view: views[0].id,
    get download() { return this.downloads.find((d) => d.id === this.os) || this.downloads[0]; },
    get activeView() { return this.views.find((v) => v.id === this.view) || this.views[0]; },
    init() {
      // Warm alternate hero views at the display's density so switching is instant.
      const hi = window.devicePixelRatio > 1;
      this.views.forEach((v) => { const i = new Image(); i.src = this.imgBase + (hi && v.img2x ? v.img2x : v.img); });
    },
    async copy(text) {
      try { await navigator.clipboard.writeText(text.replace(/^\$ /gm, "").trim()); } catch (_) { /* selectable fallback */ }
    },
  }));

  window.Alpine.data("jumpDemo", () => ({
    file: "java",
    hot: false,
    manual: false,
    pick(next) {
      this.manual = true;
      this.file = next;
      this.hot = true;
    },
    async loop() {
      if (reduced() || document.documentElement.classList.contains("still")) { this.hot = true; return; }
      const wait = (ms) => new Promise((r) => setTimeout(r, ms));
      const seen = new Promise((resolve) => {
        const io = new IntersectionObserver((e) => { if (e[0].isIntersecting) { io.disconnect(); resolve(); } }, { threshold: 0.6 });
        io.observe(this.$el);
      });
      await seen;
      while (!this.manual) {
        this.file = "java"; this.hot = false; await wait(1400);
        if (this.manual) break;
        this.hot = true; await wait(1100);
        if (this.manual) break;
        this.file = "kt"; await wait(2400);
      }
    },
  }));

  // Bind @FXML, Create Handler, then a rename: what each writes into the view and its controller.
  window.Alpine.data("syncDemo", () => ({
    step: 1,
    manual: false,
    get label() { return this.step === 2 ? "resultLabel" : "result"; },
    get words() {
      return [
        "Adds the typed @FXML field and its import",
        "Adds the attribute and handler method, each as one undo step",
        "Renames the fx:id and its controller field together",
      ][this.step] || "";
    },
    pick(next) {
      this.manual = true;
      this.step = next;
    },
    async loop() {
      if (reduced() || document.documentElement.classList.contains("still")) return;
      const wait = (ms) => new Promise((r) => setTimeout(r, ms));
      const seen = new Promise((resolve) => {
        const io = new IntersectionObserver((e) => { if (e[0].isIntersecting) { io.disconnect(); resolve(); } }, { threshold: 0.5 });
        io.observe(this.$el);
      });
      await seen;
      while (!this.manual) {
        for (const next of [-1, 0, 1, 2]) {
          if (this.manual) return;
          this.step = next;
          await wait(next === -1 ? 1200 : 2600);
        }
      }
    },
  }));
});
