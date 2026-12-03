"""Render site/og-card.html to site/static/img/og-card.png, the 1200×630 link preview card.

X, LinkedIn, Facebook, Slack, Discord and Mastodon all show a 1.91:1 PNG at this size without cropping.
Uses a headless Chromium-family browser (Edge, Chrome or Chromium, whichever is installed first).

Usage:
    uv run --with pillow python tools/og-card.py
"""
import pathlib
import shutil
import subprocess
import sys
import tempfile
from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parent.parent
SOURCE = ROOT / "site" / "og-card.html"
OUT = ROOT / "site" / "static" / "img" / "og-card.png"
SIZE = (1200, 630)
BROWSERS = ["microsoft-edge-stable", "msedge", "google-chrome-stable", "google-chrome", "chromium", "chromium-browser"]


def main() -> int:
    browser = next((b for b in map(shutil.which, BROWSERS) if b), None)
    if browser is None:
        print("No Edge, Chrome or Chromium found on PATH.", file=sys.stderr)
        return 1
    with tempfile.TemporaryDirectory() as tmp:
        shot = pathlib.Path(tmp) / "card.png"
        subprocess.run([
            browser, "--headless=new", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=1",
            f"--user-data-dir={tmp}/profile", "--allow-file-access-from-files", "--virtual-time-budget=3000",
            f"--window-size={SIZE[0]},{SIZE[1]}", f"--screenshot={shot}", SOURCE.as_uri(),
        ], check=True, capture_output=True)
        im = Image.open(shot).convert("RGB")
    if im.size != SIZE:
        print(f"Expected {SIZE}, got {im.size}.", file=sys.stderr)
        return 1
    im.save(OUT, format="PNG", optimize=True)
    print(f"{OUT.relative_to(ROOT)}: {SIZE[0]}x{SIZE[1]}, {OUT.stat().st_size / 1024:.0f} KB")
    return 0


if __name__ == "__main__":
    sys.exit(main())
