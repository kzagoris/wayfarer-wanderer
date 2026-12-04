"""Take the landing page's exact-width 1x and 2x screenshots of Wayfarer and encode them as lossless WebP.

Renders the real window headlessly (SitePicturesTests.TakeSitePictures) at the exact desktop container widths
(1152px for full-width frames, 568px/1136px for Bento dialog cards) in both 1x and 2x pixel densities so browsers
render 1:1 pixels with zero resize blur, then encodes each PNG frame as lossless WebP into site/static/img/ and
keeps the matching docs/readme/ files in sync.

Usage:
    python tools/site-pictures.py
    python tools/site-pictures.py --only debugger,problems
"""
import argparse
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile
from PIL import Image, ImageFilter

ROOT = pathlib.Path(__file__).resolve().parent.parent
SITE_IMG = ROOT / "site" / "static" / "img"
README_IMG = ROOT / "docs" / "readme"
TESTS = ROOT / "tests" / "WayfarerWanderer.Tests"
CASE = "WayfarerWanderer.Tests.SitePicturesTests.TakeSitePictures"

SHARED_WITH_README = {
    "debugger",
    "problems",
    "new-project",
    "project-structure",
    "fxml-designer",
    "compose-preview",
}

BENTO_1X_SIZE = (568, 348)


def save_lossless_webp(im: Image.Image, out: pathlib.Path) -> None:
    im.save(out, format="WEBP", lossless=True, quality=100, method=6)
    w, h = im.size
    kb = out.stat().st_size / 1024
    print(f"Wrote {out.relative_to(ROOT)} ({w}x{h}, {kb:.1f} KB lossless WebP)")


def main() -> int:
    parser = argparse.ArgumentParser(description="Regenerate exact-width 1x and 2x site screenshots as lossless WebP.")
    parser.add_argument("--only", help="Comma-separated list of picture names to capture (e.g. debugger,problems).")
    parser.add_argument("--no-build", action="store_true", help="Skip dotnet build.")
    args = parser.parse_args()

    SITE_IMG.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="wayfarer-site-pictures-") as tmp:
        env = dict(os.environ, WAYFARER_SITE_PICTURES=tmp)
        if args.only:
            env["WAYFARER_SITE_ONLY"] = args.only
        if not args.no_build:
            subprocess.run(["dotnet", "build", str(TESTS), "-c", "Debug"], cwd=ROOT, check=True)
        subprocess.run(
            ["dotnet", "test", str(TESTS), "-c", "Debug", "--no-build", "--filter", f"FullyQualifiedName={CASE}"],
            cwd=ROOT,
            env=env,
            check=True,
        )

        tmp_path = pathlib.Path(tmp)
        pngs = sorted(tmp_path.glob("*.png"))
        if not pngs:
            print("No picture was taken: the test did not run.", file=sys.stderr)
            return 1

        for png in pngs:
            stem = png.stem
            if stem.endswith("@hi"):
                base = stem[:-3]
                out_1x = SITE_IMG / f"{base}.webp"
                with Image.open(png) as im:
                    # High-quality Lanczos downsample from 2272x1392 -> 568x348 (exact 1x Bento card width).
                    down = im.resize(BENTO_1X_SIZE, Image.Resampling.LANCZOS)
                    down = down.filter(ImageFilter.UnsharpMask(radius=0.6, percent=55, threshold=2))
                    save_lossless_webp(down, out_1x)
                continue

            out = SITE_IMG / f"{stem}.webp"
            with Image.open(png) as im:
                save_lossless_webp(im, out)

            if stem.endswith("@2x"):
                base = stem[:-3]
                if base in SHARED_WITH_README and README_IMG.exists():
                    readme_out = README_IMG / f"{base}.webp"
                    shutil.copy2(out, readme_out)
                    print(f"Synced {readme_out.relative_to(ROOT)}")

    return 0


if __name__ == "__main__":
    sys.exit(main())
