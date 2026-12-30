"""Inventory a Wayfarer publish, reject IDE, language-server and debugger payloads, and check that the preview packages,
the one Skia and HarfBuzz they draw with, and their notices are there."""
import argparse
import json
import re
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("publish", type=Path)
parser.add_argument("inventory", type=Path)
args = parser.parse_args()
publish = args.publish.resolve()
manifest = publish / "WayfarerWanderer.App.deps.json"
deps = json.loads(manifest.read_text())
files = sorted(p.relative_to(publish).as_posix() for p in publish.rglob("*") if p.is_file())
libraries = sorted(deps["libraries"])
# Targets also name runtime assets which can be carried by an otherwise innocuous package.
assets = set()
for target in deps["targets"].values():
    for library in target.values():
        for section in ("runtime", "native", "runtimeTargets", "resources"):
            assets.update(library.get(section, {}))

forbidden = re.compile(
    r"(?:^|/)(?:Passenger(?:$|/|\.(?:dll|exe|App|Host|Lsp|Roslyn|DebugAdapter|DebugRelay|Debugger)\b)"
    r"|roslyn(?:/|$|-language-server|-server)|Microsoft\.CodeAnalysis\.LanguageServer"
    r"|(?:MP\.)?Microsoft\.CodeAnalysis\.(?:CSharp\.)?ExpressionEvaluator"
    r"|Microsoft\.Diagnostics\.DbgShim|(?:lib)?dbgshim\.|netcoredbg\b|vsdbg\b)", re.I)
matches = sorted(name for name in set(files) | set(libraries) | assets if forbidden.search(name)
                 and not name.startswith("notices/Passenger/"))
# The HTML preview's web view, the SVG preview's drawing and the Mermaid diagrams' layout are managed: they use the system's web view and Avalonia's own Skia
# and HarfBuzz, so a second native library of either is a mistake.
required = ["Avalonia.Controls.WebView.dll", "Svg.Skia.dll", "Svg.Model.dll", "Svg.SceneGraph.dll", "Svg.Animation.dll",
            "Svg.Custom.dll", "ExCSS.dll", "ShimSkiaSharp.dll", "SkiaSharp.dll", "HarfBuzzSharp.dll",
            "notices/Previews/NOTICES.md", "notices/Previews/MIT.txt", "notices/Previews/MS-PL.txt", "notices/Previews/MERMAID-NOTICES.md",
            *(f"Meziantou.Framework.{name}.dll" for name in ("Mermaid", "Diagrams", "Charts", "VectorGraphics", "Yaml", "Fonts",
                                                             "Geo", "Hashing", "Unicode"))]
missing = [name for name in required if name not in files]
for native in ("SkiaSharp", "HarfBuzzSharp"):
    copies = [name for name in files if re.fullmatch(rf"lib{native}\.(?:so|dll|dylib)", name.rsplit("/", 1)[-1])]
    if len(copies) != 1:
        missing.append(f"one native {native} (found {copies})")
args.inventory.parent.mkdir(parents=True, exist_ok=True)
args.inventory.write_text(json.dumps(dict(publish=str(publish), files=files, libraries=libraries,
                                          runtime_assets=sorted(assets), forbidden=matches, missing=missing), indent=2) + "\n")
if matches:
    raise SystemExit(f"Forbidden payloads: {matches}")
if missing:
    raise SystemExit(f"Missing from the publish: {missing}")
print(f"{len(files)} files, {len(libraries)} libraries, {len(assets)} runtime assets, 0 forbidden")
