#!/usr/bin/env python3
"""Encode a sequence of PNG frames into a browser-compatible H.264 MP4 feature demo video.

Designed for headless Avalonia frame captures (`window.CaptureRenderedFrame()`) so agents can
turn step-by-step screenshots or animation frames into a crisp, playable MP4 for T3 Code replies.

Usage:
    python3 tools/demo-video.py <frames-dir> <output.mp4>
    python3 tools/demo-video.py <frames-dir> <output.mp4> --hold 1.5
    python3 tools/demo-video.py <frames-dir> <output.mp4> --fps 15 --end-hold 1.5
    python3 tools/demo-video.py <frames-dir> <output.mp4> --manifest frames.json

Per-frame durations in storyboard mode (no --fps):
  1. If `--manifest` is passed, or `<frames-dir>/frames.json` exists, it is read as a JSON list of
     `{"file": "001.png", "duration": 1.5}` (seconds) or `{"file": "001.png", "ms": 1500}` objects.
  2. Otherwise, `*.png` files are sorted naturally and each filename stem may end with a duration
     tag such as `001-1.2s.png`, `002-400ms.png`, or `003_2s.png`.
  3. Frames without an explicit duration use `--hold` (default: 1.5s).
"""
from __future__ import annotations

import argparse
import json
import pathlib
import re
import shutil
import struct
import subprocess
import sys
import tempfile

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
DURATION_SUFFIX_RE = re.compile(r"[-_](\d+(?:\.\d+)?)(ms|s)$", re.IGNORECASE)
NATURAL_SPLIT_RE = re.compile(r"(\d+)")


def natural_key(path: pathlib.Path) -> list[int | str]:
    return [int(part) if part.isdigit() else part.lower() for part in NATURAL_SPLIT_RE.split(path.name)]


def read_png_size(path: pathlib.Path) -> tuple[int, int]:
    with path.open("rb") as fh:
        header = fh.read(24)
    if len(header) < 24 or header[:8] != PNG_SIGNATURE or header[12:16] != b"IHDR":
        raise ValueError(f"Not a valid PNG file: {path}")
    width, height = struct.unpack(">II", header[16:24])
    if width <= 0 or height <= 0:
        raise ValueError(f"Invalid PNG dimensions ({width}x{height}) in {path}")
    return width, height


def parse_filename_duration(path: pathlib.Path, default_hold: float) -> float:
    match = DURATION_SUFFIX_RE.search(path.stem)
    if not match:
        return default_hold
    value = float(match.group(1))
    unit = match.group(2).lower()
    seconds = value / 1000.0 if unit == "ms" else value
    if seconds <= 0:
        raise ValueError(f"Frame duration must be positive: {path.name}")
    return seconds


def load_storyboard(
    frames_dir: pathlib.Path,
    default_hold: float,
    manifest_path: pathlib.Path | None,
) -> list[tuple[pathlib.Path, float]]:
    if manifest_path is None:
        auto_manifest = frames_dir / "frames.json"
        if auto_manifest.is_file():
            manifest_path = auto_manifest

    if manifest_path is not None:
        raw = json.loads(manifest_path.read_text(encoding="utf-8"))
        if not isinstance(raw, list) or not raw:
            raise ValueError(f"Manifest must be a non-empty JSON list: {manifest_path}")
        entries: list[tuple[pathlib.Path, float]] = []
        for idx, item in enumerate(raw):
            if not isinstance(item, dict) or "file" not in item:
                raise ValueError(f"Manifest entry {idx} must be an object with a 'file' field.")
            frame = pathlib.Path(item["file"])
            if not frame.is_absolute():
                frame = frames_dir / frame
            if not frame.is_file():
                raise FileNotFoundError(f"Manifest frame not found: {frame}")
            if "ms" in item:
                duration = float(item["ms"]) / 1000.0
            elif "duration" in item:
                duration = float(item["duration"])
            else:
                duration = parse_filename_duration(frame, default_hold)
            if duration <= 0:
                raise ValueError(f"Manifest entry {idx} has non-positive duration: {duration}")
            entries.append((frame.resolve(), duration))
        return entries

    pngs = sorted(frames_dir.glob("*.png"), key=natural_key)
    if not pngs:
        raise FileNotFoundError(f"No PNG frames found in {frames_dir}")
    return [(png.resolve(), parse_filename_duration(png, default_hold)) for png in pngs]


def load_fixed_fps(
    frames_dir: pathlib.Path,
    fps: float,
    end_hold: float,
) -> list[tuple[pathlib.Path, float]]:
    if fps <= 0:
        raise ValueError("--fps must be positive.")
    if end_hold < 0:
        raise ValueError("--end-hold cannot be negative.")
    pngs = sorted(frames_dir.glob("*.png"), key=natural_key)
    if not pngs:
        raise FileNotFoundError(f"No PNG frames found in {frames_dir}")
    step = 1.0 / fps
    entries = [(png.resolve(), step) for png in pngs]
    if end_hold > 0:
        last_path, _ = entries[-1]
        entries[-1] = (last_path, max(step, end_hold))
    return entries


def escape_concat_path(path: pathlib.Path) -> str:
    return str(path).replace("'", r"'\''")


def even(n: int) -> int:
    return n if n % 2 == 0 else n + 1


def normalize_frame(
    ffmpeg: str,
    src: pathlib.Path,
    dst: pathlib.Path,
    out_w: int,
    out_h: int,
) -> None:
    vf = (
        f"scale={out_w}:{out_h}:force_original_aspect_ratio=decrease,"
        f"pad={out_w}:{out_h}:(ow-iw)/2:(oh-ih)/2:color=#1e1e1e"
    )
    subprocess.run(
        [
            ffmpeg,
            "-y",
            "-hide_banner",
            "-loglevel",
            "error",
            "-i",
            str(src),
            "-vf",
            vf,
            "-frames:v",
            "1",
            str(dst),
        ],
        check=True,
    )


def encode_video(
    entries: list[tuple[pathlib.Path, float]],
    output_path: pathlib.Path,
    out_fps: int,
    crf: int,
) -> tuple[int, int, float]:
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        raise RuntimeError("ffmpeg was not found on PATH. Install ffmpeg to encode feature demo videos.")

    sizes = [read_png_size(path) for path, _ in entries]
    unique_sizes = set(sizes)
    out_w = even(max(w for w, _ in unique_sizes))
    out_h = even(max(h for _, h in unique_sizes))
    total_duration = sum(duration for _, duration in entries)

    output_path.parent.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="wayfarer-demo-video-") as tmp:
        tmp_dir = pathlib.Path(tmp)
        normalized_entries: list[tuple[pathlib.Path, float]] = []

        if len(unique_sizes) > 1:
            # Normalize mixed-resolution frames upfront so ffmpeg's concat demuxer never
            # reinitializes its filtergraph mid-stream (which would reset fps/timestamps).
            cache: dict[pathlib.Path, pathlib.Path] = {}
            for idx, ((path, duration), size) in enumerate(zip(entries, sizes)):
                if size == (out_w, out_h):
                    normalized_entries.append((path, duration))
                    continue
                if path not in cache:
                    norm_path = tmp_dir / f"norm-{idx:05d}.png"
                    normalize_frame(ffmpeg, path, norm_path, out_w, out_h)
                    cache[path] = norm_path
                normalized_entries.append((cache[path], duration))
            vf = f"fps={out_fps},format=yuv420p"
        else:
            normalized_entries = entries
            width, height = next(iter(unique_sizes))
            if out_w == width and out_h == height:
                vf = f"fps={out_fps},format=yuv420p"
            else:
                vf = f"pad={out_w}:{out_h}:0:0:color=black,fps={out_fps},format=yuv420p"

        concat_file = tmp_dir / "frames.txt"
        lines = ["ffconcat version 1.0"]
        for path, duration in normalized_entries:
            lines.append(f"file '{escape_concat_path(path)}'")
            lines.append(f"duration {duration:.6f}")
        # ffmpeg's concat demuxer ignores the final duration unless the last file is repeated.
        lines.append(f"file '{escape_concat_path(normalized_entries[-1][0])}'")
        concat_file.write_text("\n".join(lines) + "\n", encoding="utf-8")

        cmd = [
            ffmpeg,
            "-y",
            "-hide_banner",
            "-loglevel",
            "error",
            "-f",
            "concat",
            "-safe",
            "0",
            "-i",
            str(concat_file),
            "-vf",
            vf,
            "-t",
            f"{total_duration:.6f}",
            "-c:v",
            "libx264",
            "-preset",
            "medium",
            "-crf",
            str(crf),
            "-pix_fmt",
            "yuv420p",
            "-movflags",
            "+faststart",
            str(output_path),
        ]
        subprocess.run(cmd, check=True)

    return out_w, out_h, total_duration


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Encode headless PNG frames into an H.264 MP4 feature demo video."
    )
    parser.add_argument("frames_dir", type=pathlib.Path, help="Directory containing PNG frames.")
    parser.add_argument("output", type=pathlib.Path, help="Output .mp4 path (e.g. artifacts/demo/feature.mp4).")
    parser.add_argument(
        "--hold",
        type=float,
        default=1.5,
        help="Default hold duration in seconds per frame in storyboard mode (default: 1.5).",
    )
    parser.add_argument(
        "--manifest",
        type=pathlib.Path,
        default=None,
        help="Optional JSON manifest listing frames and durations (auto-detected if <frames_dir>/frames.json exists).",
    )
    parser.add_argument(
        "--fps",
        type=float,
        default=None,
        help="Encode all sorted PNGs at a fixed input framerate instead of storyboard mode.",
    )
    parser.add_argument(
        "--end-hold",
        type=float,
        default=1.5,
        help="How long to hold the final frame in seconds when using --fps (default: 1.5).",
    )
    parser.add_argument(
        "--out-fps",
        type=int,
        default=30,
        help="Output container framerate (default: 30).",
    )
    parser.add_argument(
        "--crf",
        type=int,
        default=18,
        help="H.264 CRF quality (lower is sharper, default: 18).",
    )
    parser.add_argument(
        "--label",
        default="Feature demo",
        help="Alt label for the printed Markdown embed snippet.",
    )
    args = parser.parse_args()

    frames_dir = args.frames_dir.resolve()
    if not frames_dir.is_dir():
        print(f"Frames directory does not exist: {frames_dir}", file=sys.stderr)
        return 1

    output_path = args.output.resolve()
    if args.hold <= 0:
        print("--hold must be positive.", file=sys.stderr)
        return 1
    if args.out_fps <= 0:
        print("--out-fps must be positive.", file=sys.stderr)
        return 1

    try:
        if args.fps is not None:
            entries = load_fixed_fps(frames_dir, args.fps, args.end_hold)
        else:
            entries = load_storyboard(frames_dir, args.hold, args.manifest.resolve() if args.manifest else None)

        out_w, out_h, duration = encode_video(entries, output_path, args.out_fps, args.crf)
    except (FileNotFoundError, ValueError, RuntimeError, subprocess.CalledProcessError) as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1

    size_kb = output_path.stat().st_size / 1024.0
    print(f"Wrote {output_path} ({out_w}x{out_h}, {len(entries)} frames, {duration:.2f}s, {size_kb:.1f} KB)")
    print(f"Embed: ![{args.label}]({output_path})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
