"""Generate the current release's What's New pictures from real headless UI tests (requires Pillow)."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import signal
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


def selection(folder, videos=False):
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
        if "video" in item and (name == "quick-fixes" or item["video"] != name + ".mp4"):
            raise ValueError(f"Invalid video for {name}")
        selected[name] = SCENARIOS[name]
    return {item["scenario"]: selected[item["scenario"]] for item in items if not videos or "video" in item}


def crop(folder, name, bounds):
    x, y = map(int, (folder / f"{name}.txt").read_text().split())
    dx, dy, width, height = bounds
    left, top = x + dx, y + dy
    with Image.open(folder / f"{name}.png") as frame:
        if left < 0 or top < 0 or left + width > frame.width or top + height > frame.height:
            raise ValueError(f"{name} crop outside the rendered window")
        return frame.crop((left, top, left + width, top + height))


def encode(folder, name):
    # Hold the last frame for four seconds so there's time to read the results.
    strip = Image.new("RGB", (720, 5 * 200))
    for i, top in enumerate((-33, -33, 0, 0, -33)):
        key = name if i == 4 else f"{name}-{i}"
        frame = crop(folder, key, (0, top, 720, 200))
        strip.paste(frame, (0, i * 200))
        frame.save(folder / f"frame{i}.png")
    frame.save(folder / "frame5.png")
    companion = folder / f"{name}.frames.webp"
    strip.save(companion, lossless=True, method=6)
    movie = folder / f"{name}.mp4"
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-framerate", "1/2", "-i", "frame%d.png",
                    "-an", "-r", "24", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "12",
                    "-movflags", "+faststart", movie.name], cwd=folder, check=True, timeout=60)
    if any(not 0 < asset.stat().st_size <= 1024 * 1024 for asset in (movie, companion)):
        raise ValueError(f"Unexpected asset size for {name}")
    with tempfile.TemporaryFile() as report:
        subprocess.run(["ffprobe", "-v", "error", "-show_entries",
                        "stream=codec_name,width,height:format=duration", "-of", "json", movie],
                       check=True, stdout=report, timeout=10)
        report.seek(0)
        metadata = json.loads(report.read(4096))
    if metadata["streams"] != [{"codec_name": "h264", "width": 720, "height": 200}] or not (
            8 <= float(metadata["format"]["duration"]) <= 15):
        raise ValueError(f"Invalid video for {name}")
    print(companion.name, hashlib.sha256(companion.read_bytes()).hexdigest())
    return movie, companion


def capture(command, tmp, videos):
    # Keep the test host and its children together so an interrupted capture leaves no writers.
    with subprocess.Popen(command, cwd=ROOT, start_new_session=os.name != "nt",
                          env=dict(os.environ, WAYFARER_RELEASE_PICTURES=tmp,
                                   WAYFARER_RELEASE_VIDEO=str(int(videos)))) as process:
        try:
            result = process.wait(timeout=900)
            if result:
                raise subprocess.CalledProcessError(result, command)
        except (KeyboardInterrupt, subprocess.TimeoutExpired):
            if process.poll() is None:
                if os.name == "nt":
                    subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], check=False)
                else:
                    os.killpg(process.pid, signal.SIGKILL)
            raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--videos", action="store_true", help="Generate silent clips with FFmpeg and ffprobe")
    parser.add_argument("--no-build", action="store_true", help="Use an existing Debug build")
    args = parser.parse_args()
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    output = ROOT / "docs/releases" / version
    selected = selection(output, args.videos)
    if not selected:
        return
    if args.videos:
        output = ROOT / "artifacts/release-media" / version
        output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        cases = "|".join(f"FullyQualifiedName~{case}" for case, _ in selected.values())
        command = ["dotnet", "test", str(TESTS), "-c", "Debug", "--filter", cases]
        if args.no_build:
            command.append("--no-build")
        capture(command, tmp, args.videos)
        assets = []
        for name, (_, bounds) in selected.items():
            if args.videos:
                assets.extend(encode(Path(tmp), name))
            else:
                picture = Path(tmp) / f"{name}.webp"
                crop(Path(tmp), name, bounds).save(picture, lossless=True, method=6)
                assets.append(picture)
        for asset in assets:
            target = output / asset.name
            target.write_bytes(asset.read_bytes())
            print(f"Wrote {target.relative_to(ROOT)}")


if __name__ == "__main__":
    def terminate(signum, frame):
        raise KeyboardInterrupt

    signal.signal(signal.SIGTERM, terminate)
    main()
