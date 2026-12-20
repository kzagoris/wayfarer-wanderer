"""Generate the current release's What's New pictures from real headless UI tests (requires Pillow)."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
TESTS = ROOT / "tests/WayfarerWanderer.Tests"
# Fully qualified test suffix, then the crop relative to the control in ReleasePictures.CaptureAsync.
SCENARIOS = {
    "git-history": ("FileHistoryTests.SelectionHistoryPicture", (0, -33, 350, 148)),
    "base-symbols": ("RelatedSymbolsTests.ObjectIsNoBaseOfATypeThatHasItOnlyThroughAnother", (0, -33, 350, 148)),
    "quick-fixes": ("LightBulbTests.LitForAFixOfALinesProblemUnlitForRefactoringsAloneNoneForNothingAndNothingAskedTwice",
                    (-5, -55, 295, 117)),
}


def selection(folder):
    manifest = json.loads((folder / "highlights.json").read_text(encoding="utf-8"))
    items = manifest["highlights"]
    if manifest["version"] != folder.name or not 1 <= len(items) <= 3:
        raise ValueError("Expected one to three highlights for " + folder.name)
    selected = {}
    for item in items:
        name = item["scenario"]
        if name not in SCENARIOS or name in selected or item["image"] != name + ".webp":
            raise ValueError(f"Unknown, duplicate or mismatched scenario: {name}")
        if not item["title"].strip() or not item["description"].strip():
            raise ValueError(f"Missing copy for {name}")
        selected[name] = SCENARIOS[name]
    return selected


def crop(folder, name, bounds):
    x, y = map(int, (folder / f"{name}.txt").read_text().split())
    dx, dy, width, height = bounds
    left, top = x + dx, y + dy
    with Image.open(folder / f"{name}.png") as frame:
        if left < 0 or top < 0 or left + width > frame.width or top + height > frame.height:
            raise ValueError(f"{name} crop outside the rendered window")
        picture = frame.crop((left, top, left + width, top + height))
        picture.save(folder / f"{name}.webp", lossless=True, method=6)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--no-build", action="store_true", help="Use an existing Debug build")
    args = parser.parse_args()
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    output = ROOT / "docs/releases" / version
    selected = selection(output)
    with tempfile.TemporaryDirectory() as tmp:
        cases = "|".join(f"FullyQualifiedName~{case}" for case, _ in selected.values())
        command = ["dotnet", "test", str(TESTS), "-c", "Debug", "--filter", cases]
        if args.no_build:
            command.append("--no-build")
        subprocess.run(command, cwd=ROOT, check=True, env=dict(os.environ, WAYFARER_RELEASE_PICTURES=tmp))
        for name, (_, bounds) in selected.items():
            crop(Path(tmp), name, bounds)
        for name in selected:
            target = output / f"{name}.webp"
            target.write_bytes((Path(tmp) / target.name).read_bytes())
            print(f"Wrote {target.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
