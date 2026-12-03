# Wayfarer Wanderer site

The landing page: Hugo + Tailwind CSS v4 (Hugo's `css.TailwindCSS`) + Alpine.js.

```sh
cd site
npm install
hugo server            # http://localhost:1313
hugo --minify          # static output in site/public, hostable anywhere (GitHub Pages, Cloudflare Pages, Netlify)
```

- Product facts (links, downloads, commands, keys, shipped list): `data/product.yaml`. Page: `layouts/home.html`.
- Styles and motion: `assets/css/standard.css`; behaviour: `assets/js/standard.js`.
- Brand: Ridgeline (`docs/brand/ridgeline.svg`), Deep Teal `#103D40` and Trail Amber `#FFBE50`. The favicon and
  `static/img/icon.{png,svg}` are exported from that master.
- Theme renders come from `src/WayfarerWanderer.App/Shell/Assets/FirstStart/` and feature screenshots come from
  `tools/site-pictures.py` (exact-width 1× and 2× lossless WebP written to `static/img/` and synced to `docs/readme/`).
- Link preview (X, LinkedIn, Slack, Discord…): `static/img/og-card.png`, 1200×630, rendered from `og-card.html` by
  `uv run --with pillow python ../tools/og-card.py`. Previews need absolute URLs, so `baseURL` in `hugo.toml` stays the
  full `https://` address. Head tags, JSON-LD, the sitemap and `robots.txt` come from `layouts/baseof.html` and
  `layouts/robots.txt`.
- Scroll motion uses CSS scroll-driven animations, with an IntersectionObserver fallback; reduced motion turns it off.
  Add `?still` to the URL to freeze it for screenshots.
