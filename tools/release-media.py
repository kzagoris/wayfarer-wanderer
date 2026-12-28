"""Prepare and verify What's New media and release downloads."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
TESTS = ROOT / "tests/WayfarerWanderer.Tests"
UPDATES = "WayfarerWanderer-release.json"  # Written by release-file.py and read first by the in-app updater.
# Fully qualified test suffix, then the crop relative to the control in ReleasePictures.CaptureAsync.
SCENARIOS = {
    "git-history": ("FileHistoryTests.SelectionHistoryPicture", (0, -33, 350, 148)),
    "base-symbols": ("RelatedSymbolsTests.ObjectIsNoBaseOfATypeThatHasItOnlyThroughAnother", (0, -33, 350, 148)),
    "quick-fixes": ("LightBulbTests.LitForAFixOfALinesProblemUnlitForRefactoringsAloneNoneForNothingAndNothingAskedTwice",
                    (-5, -55, 295, 117)),
    "db-deck": ("DatabaseWindowTests.DbDeckPicture", (0, -33, 350, 162)),
    "containers": ("ContainersTests.ContainersPicture", (0, -33, 350, 165)),
    "linked-builds": ("LinkedWindowTests.LinkedBuildsPicture", (0, -33, 350, 148)),
}


def selection(folder, videos=False, *, manifest=None):
    if manifest is None:
        manifest = json.loads((folder / "highlights.json").read_text(encoding="utf-8"))
    if not isinstance(manifest, dict) or set(manifest) != {"version", "highlights"}:
        raise ValueError("Expected version and highlights in highlights.json")
    items = manifest["highlights"]
    if manifest["version"] != folder.name or not isinstance(items, list) or not 1 <= len(items) <= 3:
        raise ValueError("Expected one to three highlights for " + folder.name)
    selected = {}
    for item in items:
        allowed = {"title", "description", "image", "scenario", "video", "framesSha256", "videoSha256", "imageSha256"}
        if not isinstance(item, dict) or set(item) - allowed or not all(isinstance(value, str) for value in item.values()):
            raise ValueError(f"Unexpected highlight fields or values: {item}")
        name = item["scenario"]
        if name not in SCENARIOS or name in selected or item["image"] != name + ".webp":
            raise ValueError(f"Unknown, duplicate or mismatched scenario: {name}")
        if not item["title"].strip() or not item["description"].strip():
            raise ValueError(f"Missing copy for {name}")
        if "video" in item and (name in ("quick-fixes", "linked-builds") or item["video"] != name + ".mp4"):
            raise ValueError(f"Invalid video for {name}")
        if "video" not in item and ("framesSha256" in item or "videoSha256" in item):
            raise ValueError(f"Remove video digests from screenshot-only {name}")
        selected[name] = SCENARIOS[name]
    return {item["scenario"]: selected[item["scenario"]] for item in items if not videos or "video" in item}


def crop(folder, name, bounds):
    from PIL import Image
    x, y = map(int, (folder / f"{name}.txt").read_text().split())
    dx, dy, width, height = bounds
    left, top = x + dx, y + dy
    with Image.open(folder / f"{name}.png") as frame:
        if left < 0 or top < 0 or left + width > frame.width or top + height > frame.height:
            raise ValueError(f"{name} crop outside the rendered window")
        return frame.crop((left, top, left + width, top + height))


def encode(folder, name):
    from PIL import Image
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
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-xerror", "-i", movie, "-f", "null", "-"],
                   check=True, timeout=30)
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


def digest(path):
    if path.is_symlink() or not path.is_file() or not path.stat().st_size:
        raise ValueError(f"Missing, linked or empty asset: {path}")
    with path.open("rb") as stream:
        result = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
        return result.hexdigest()


def media_hash(path):
    if path.stat().st_size > 1024 * 1024:
        raise ValueError(f"Media exceeds 1 MiB: {path}")
    return digest(path)


def verify(folder, assets):
    """Packaging uses only the standard library. The tagged checkout carries the validated hashes."""
    manifest = folder / "highlights.json"
    if not manifest.exists():
        return {}
    data = json.loads(manifest.read_text(encoding="utf-8"))
    scenarios = selection(folder, manifest=data)
    if {p.name for p in folder.glob("*.webp")} != {name + ".webp" for name in scenarios}:
        raise ValueError(f"Missing or stray bundled WebP in {folder}")
    expected = {}
    for item in data["highlights"]:
        if media_hash(folder / item["image"]) != item.get("imageSha256"):
            raise ValueError("Unprepared poster: " + item["image"])
        if "video" in item:
            for name, key in [(item["video"], "videoSha256"), (item["scenario"] + ".frames.webp", "framesSha256")]:
                value = item.get(key, "")
                if not re.fullmatch("[0-9a-f]{64}", value) or (assets and media_hash(assets / name) != value):
                    raise ValueError("Missing or incorrect SHA-256 for " + name)
                expected[name] = value
    return expected


def inventory(folder, assets, directory, assemble):
    version = folder.name
    media = verify(folder, assets if assemble else directory)
    package = f"WayfarerWanderer-{version}-win-x64-full.nupkg"
    feed = "releases.win-x64.json"
    packages = {package, feed} | {"WayfarerWanderer-" + suffix for suffix in (
        "windows-x64.exe", "windows-x64-portable.zip", "macos-arm64.dmg", "macos-arm64.zip",
        "linux-x64.tar.gz", "linux-x64.AppImage")}
    sums = directory / "SHA256SUMS"
    expected = packages if assemble else packages | set(media) | {sums.name, UPDATES}
    difference = expected ^ {file.name for file in directory.iterdir()}
    if difference:
        raise ValueError(f"Missing or unexpected downloads: {sorted(difference)}")
    hashes = {name: digest(directory / name) for name in packages}
    if (directory / feed).stat().st_size > 1024 * 1024:
        raise ValueError("Unexpected Velopack feed size")
    entries = json.loads((directory / feed).read_text(encoding="utf-8"))["Assets"]
    if (not isinstance(entries, list) or len(entries) != 1 or entries[0]["Version"] != version or entries[0]["FileName"] != package
            or str(entries[0]["SHA256"]).lower() != hashes[package]):
        raise ValueError("Velopack feed doesn't match " + package)
    checks = "".join(f"{value}  {name}\n" for name, value in sorted((hashes | media).items()))
    if assemble:
        for name in media:
            shutil.copyfile(assets / name, directory / name)
        sums.write_text(checks, encoding="ascii", newline="\n")
        # After SHA256SUMS: the manifest lists it, and it leaves the manifest out.
        subprocess.run([sys.executable, "-I", str(ROOT / "tools/release-file.py"), version, str(directory),
                        str(folder.parent)], check=True, timeout=60)
        inventory(folder, assets, directory, False)
    elif (sums.is_symlink() or sums.stat().st_size > 16384
          or sorted(sums.read_bytes().splitlines()) != sorted(checks.encode().splitlines())):
        raise ValueError("SHA256SUMS doesn't match the release inventory")
    else:
        manifest = directory / UPDATES
        if manifest.is_symlink() or manifest.stat().st_size > 1024 * 1024:
            raise ValueError("Unexpected update manifest")
        record = json.loads(manifest.read_text(encoding="utf-8"))
        files = [{"name": name, "size": (directory / name).stat().st_size} for name in sorted(expected - {UPDATES})]
        if not isinstance(record, dict) or record.get("format") != 1 or record.get("tag") != "v" + version or record.get("files") != files:
            raise ValueError(UPDATES + " doesn't match the release inventory")


def channel_links(data):
    """Reuse the tagged posters and the release MP4s without a second upload of the pictures."""
    version = data["version"]
    repo = "kzagoris/wayfarer-wanderer"
    links = []
    for item in data["highlights"]:
        link = dict(title=item["title"], description=item["description"],
                    poster=f"https://raw.githubusercontent.com/{repo}/v{version}/docs/releases/{version}/{item['image']}")
        if "video" in item:
            link["download"] = f"https://github.com/{repo}/releases/download/v{version}/{item['video']}"
        links.append(link)
    return json.dumps(links, indent=2, ensure_ascii=False) + "\n"


def generate(folder, output, prepare, videos, no_build):
    manifest = folder / "highlights.json"
    original = manifest.read_bytes()
    data = json.loads(original)
    selected = selection(folder, videos, manifest=data)
    if not selected:
        return
    # A release agent may edit the inputs while the headless tests are running.
    targets = [folder / (name + ".webp") for name in selected] if not videos else []
    before = {path: digest(path) if path.exists() else None for path in targets}
    clips = {item["scenario"] for item in data["highlights"] if "video" in item and (prepare or videos)}
    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output) as tmp:
        stage = Path(tmp)
        cases = "|".join(f"FullyQualifiedName~{case}" for case, _ in selected.values())
        command = ["dotnet", "test", str(TESTS), "-c", "Debug", "--filter", cases]
        if no_build:
            command.append("--no-build")
        capture(command, tmp, bool(clips))
        files = []
        for item in data["highlights"]:
            name = item["scenario"]
            if not videos:
                picture = stage / item["image"]
                bounds = selected[name][1]
                crop(stage, name, bounds).save(picture, lossless=True, method=6)
                check_image(picture, bounds[2:])
                item["imageSha256"] = media_hash(picture)
                files.append((picture, folder))
            if name in clips:
                movie, strip = encode(stage, name)
                check_image(strip, (720, 1000))
                item["videoSha256"] = media_hash(movie)
                item["framesSha256"] = media_hash(strip)
                files.extend([(movie, output), (strip, output)])
            else:
                item.pop("videoSha256", None)
                item.pop("framesSha256", None)
        if original != manifest.read_bytes():
            raise ValueError("Manifest changed during capture")
        for path, previous in before.items():
            if (digest(path) if path.exists() else None) != previous:
                raise ValueError(f"Poster changed during capture: {path}")
        for asset, destination in files:
            asset.replace(destination / asset.name)
        if prepare:
            updated = stage / manifest.name
            updated.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
            links = stage / "links.json"
            links.write_text(channel_links(data), encoding="utf-8")
            links.replace(output / links.name)
            updated.replace(manifest)
            verify(folder, output)


def check_image(path, size):
    from PIL import Image
    with Image.open(path) as image:
        if image.format != "WEBP" or image.size != size or image.is_animated:
            raise ValueError(f"Invalid WebP: {path}")
        image.load()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--videos", action="store_true", help="Preview clips without editing the manifest")
    mode.add_argument("--prepare", action="store_true", help="Capture posters and clips and seal the manifest")
    mode.add_argument("--verify", action="store_true", help="Check local media or --downloads DIR")
    mode.add_argument("--assemble", type=Path, help="Add media, SHA256SUMS and the update manifest to a folder of packages")
    mode.add_argument("--manifest-only", action="store_true", help="Validate tagged package inputs on CI")
    mode.add_argument("--ci-publish", action="store_true", help="Refuse CI publication if local assets are needed")
    parser.add_argument("--downloads", type=Path)
    parser.add_argument("--no-build", action="store_true")
    args = parser.parse_args()
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    if not re.fullmatch(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}", version):
        parser.error("Expected X.Y.Z in Directory.Build.props")
    folder = ROOT / "docs/releases" / version
    assets = ROOT / "artifacts/release-media" / version
    for path in (folder, assets):
        if path.resolve() != path or (path / "highlights.json").is_symlink():
            parser.error(f"Unexpected symlink in {path}")
    if args.downloads and not args.verify:
        parser.error("--downloads requires --verify")
    if args.assemble or args.downloads:
        inventory(folder, assets, args.assemble or args.downloads, bool(args.assemble))
    elif args.manifest_only or args.ci_publish:
        if verify(folder, None) and args.ci_publish:
            parser.error("Video release: build macOS only and assemble locally with --assemble")
    elif args.verify:
        verify(folder, assets)
    elif (folder / "highlights.json").exists():
        generate(folder, assets, args.prepare, args.videos, args.no_build)
    print(f"What's New {version}: OK")


if __name__ == "__main__":
    def terminate(signum, frame):
        raise KeyboardInterrupt

    signal.signal(signal.SIGTERM, terminate)
    try:
        main()
    except ModuleNotFoundError as error:
        raise SystemExit("Install Pillow for local capture (python -m pip install Pillow).") from error
    except (ValueError, KeyError, TypeError, OSError, subprocess.SubprocessError) as error:
        raise SystemExit(f"Release media: {error}. Check against the prepared release. Run --prepare only before tagging.") from error
