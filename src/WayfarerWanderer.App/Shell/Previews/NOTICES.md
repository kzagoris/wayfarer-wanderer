# HTML, SVG and Markdown previews: third-party notices

Wayfarer Wanderer shows an HTML file's page in the system's own web view and draws an SVG file's picture and a Markdown
file's Mermaid diagrams with the packages below. The licence texts are beside this file: `MIT.txt`, `MS-PL.txt` and, for
what the diagrams' packages carry, `MERMAID-NOTICES.md`. The packages are carried unchanged.

| Package | Used for | Licence | Copyright |
|---|---|---|---|
| `Avalonia.Controls.WebView` | an HTML file's page, in WebView2, WKWebView or WebKitGTK, which are the system's own and not carried | MIT | Copyright 2019-2026 © AvaloniaUI OÜ |
| `Svg.Skia`, `Svg.Model`, `Svg.Animation`, `Svg.SceneGraph`, `ShimSkiaSharp` | an SVG file's picture, drawn with Skia | MIT | Copyright © Wiesław Šoltés 2026 |
| `Svg.Custom` | Svg.Skia's model of an SVG document, a build of SVG.NET's (https://github.com/svg-net/SVG) | MS-PL | Copyright © Wiesław Šoltés 2026 |
| `ExCSS` | Svg.Custom's reading of an SVG's CSS | MIT | no copyright line; its author: Tyler Brinks |
| `Meziantou.Framework.Mermaid`, `Meziantou.Framework.Diagrams`, `Meziantou.Framework.Charts`, `Meziantou.Framework.VectorGraphics`, `Meziantou.Framework.Yaml`, `Meziantou.Framework.Fonts`, `Meziantou.Framework.Geo`, `Meziantou.Framework.Hashing`, `Meziantou.Framework.Unicode` | a Markdown preview's Mermaid diagrams, read, laid out and written as SVG | MIT; what they carry: Mermaid's colours and shapes, dagre's layout, venn.js and SharpYaml, MIT; fmin, V8's port of fdlibm and Adobe's glyph list, BSD-3-Clause; d3-format's number format, d3-shape's curves and the ticks of d3-array, d3-time and d3-time-format, ISC; the Unicode Character Database, Unicode-3.0; Adobe's Core 14 font metrics, under their own notice | Copyright (c) Gérald Barré |
