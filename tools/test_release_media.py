"""Run with Pillow installed. Clip tests require FFmpeg and ffprobe."""
import json
from pathlib import Path
import runpy
import shutil
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image

media = runpy.run_path(str(Path(__file__).with_name("release-media.py")))


class ReleaseMediaTests(unittest.TestCase):
    def test_optional_video(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            item = dict(scenario="git-history", image="git-history.webp", title="History", description="Select lines.")

            def select(video):
                (folder / "highlights.json").write_text(json.dumps(dict(version=folder.name, highlights=[item])))
                return list(media["selection"](folder, video))

            self.assertEqual(["git-history"], select(False))
            self.assertEqual([], select(True))
            item["video"] = "../git-history.mp4"
            with self.assertRaises(ValueError):
                select(True)
            item["video"] = "git-history.mp4"
            self.assertEqual(["git-history"], select(True))

    def fixture(self, tmp, video=False):
        folder = Path(tmp) / "1.2.3"
        folder.mkdir()
        item = dict(scenario="git-history", image="git-history.webp", title="History", description="Select lines.")
        if video:
            item["video"] = "git-history.mp4"
        (folder / "highlights.json").write_text(json.dumps(dict(version=folder.name, highlights=[item])))
        return folder

    @staticmethod
    def capture(command, tmp, videos):
        for suffix in (["-0", "-1", "-2", "-3", ""] if videos else [""]):
            Image.new("RGB", (720, 240)).save(Path(tmp) / f"git-history{suffix}.png")
            (Path(tmp) / f"git-history{suffix}.txt").write_text("0 33")

    @staticmethod
    def packages(folder):
        downloads = folder / "downloads"
        downloads.mkdir()
        package = "WayfarerWanderer-1.2.3-win-x64-full.nupkg"
        for name in ("windows-x64.exe", "windows-x64-portable.zip", "macos-arm64.dmg", "macos-arm64.zip",
                     "linux-x64.tar.gz", "linux-x64.AppImage", "1.2.3-win-x64-full.nupkg"):
            (downloads / ("WayfarerWanderer-" + name)).write_bytes(b"package")
        entry = dict(Version=folder.name, FileName=package, SHA256=media["digest"](downloads / package))
        (downloads / "releases.win-x64.json").write_text(json.dumps(dict(Assets=[entry])))
        return downloads, package

    def test_no_highlights_and_poster_only(self):
        with tempfile.TemporaryDirectory() as tmp, patch.dict(media["generate"].__globals__, capture=self.capture):
            self.assertEqual({}, media["verify"](Path(tmp), None))
            folder = self.fixture(tmp)
            media["generate"](folder, folder / "out", True, False, True)
            self.assertEqual({}, media["verify"](folder, None))
            self.assertNotIn("download", json.loads((folder / "out/links.json").read_text())[0])
            downloads, _ = self.packages(folder)
            media["inventory"](folder, folder / "out", downloads, True)
            self.assertEqual(8, len((downloads / "SHA256SUMS").read_text().splitlines()))
            manifest = downloads / "WayfarerWanderer-release.json"
            record = json.loads(manifest.read_text(encoding="utf-8"))
            self.assertEqual("v1.2.3", record["tag"])
            self.assertEqual(9, len(record["files"]))
            # CI writes the two files in separate steps before the same check.
            media["inventory"](folder, None, downloads, False)
            for change in (dict(tag="v1.2.4"), dict(format=2), dict(files=record["files"][1:])):
                manifest.write_text(json.dumps(record | change), encoding="utf-8")
                with self.assertRaises(ValueError):
                    media["inventory"](folder, None, downloads, False)
            (folder / "git-history.webp").write_bytes(b"bad")
            with self.assertRaises(ValueError):
                media["verify"](folder, None)

    @unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "FFmpeg required")
    def test_release_inventory_and_tampering(self):
        with tempfile.TemporaryDirectory() as tmp, patch.dict(media["generate"].__globals__, capture=self.capture):
            folder = self.fixture(tmp, True)
            out = folder / "out"
            media["generate"](folder, out, True, False, True)
            links = json.loads((out / "links.json").read_text(encoding="utf-8"))
            self.assertTrue(links[0]["download"].endswith("/download/v1.2.3/git-history.mp4"))
            self.assertTrue(links[0]["poster"].endswith("/v1.2.3/docs/releases/1.2.3/git-history.webp"))
            downloads, package = self.packages(folder)
            media["inventory"](folder, out, downloads, True)
            for name in ("git-history.frames.webp", "git-history.mp4", "SHA256SUMS",
                         "WayfarerWanderer-release.json", package):
                asset = downloads / name
                original = asset.read_bytes()
                asset.unlink()
                with self.assertRaises((ValueError, FileNotFoundError)):
                    media["inventory"](folder, out, downloads, False)
                asset.write_bytes(b"corrupt")
                with self.assertRaises(ValueError):
                    media["inventory"](folder, out, downloads, False)
                asset.write_bytes(original)

    def test_failed_encode_leaves_manifest_untouched(self):
        with tempfile.TemporaryDirectory() as tmp, patch.dict(media["generate"].__globals__, capture=self.capture):
            folder = self.fixture(tmp, True)
            manifest = folder / "highlights.json"
            original = manifest.read_bytes()
            with patch("subprocess.run", side_effect=FileNotFoundError("ffmpeg")), self.assertRaises(FileNotFoundError):
                media["generate"](folder, folder / "out", True, False, True)
            self.assertEqual(original, manifest.read_bytes())
            self.assertEqual([], list((folder / "out").iterdir()))
            with self.assertRaises(ValueError):
                media["verify"](folder, None)

    def test_interrupted_capture_removes_frames(self):
        folders = []

        def interrupt(command, folder, videos):
            folders.append(Path(folder))
            (Path(folder) / "frame0.png").touch()
            raise KeyboardInterrupt

        with tempfile.TemporaryDirectory() as tmp, patch.dict(media["generate"].__globals__, capture=interrupt):
            folder = self.fixture(tmp)
            with self.assertRaises(KeyboardInterrupt):
                media["generate"](folder, folder / "out", True, False, True)
            self.assertFalse((folder / "git-history.webp").exists())
        self.assertFalse(folders[0].exists())

    @unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "FFmpeg required")
    def test_silent_clip_and_strip(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            for i, suffix in enumerate(["-0", "-1", "-2", "-3", ""]):
                name = "git-history" + suffix
                Image.new("RGB", (720, 240), (i * 50, 0, 0)).save(folder / (name + ".png"))
                (folder / (name + ".txt")).write_text("0 33")
            movie, strip = media["encode"](folder, "git-history")
            self.assertTrue(movie.is_file())
            with Image.open(strip) as frames:
                self.assertEqual((720, 1000), frames.size)
                self.assertEqual([0, 50, 100, 150, 200], [frames.getpixel((0, i * 200))[0] for i in range(5)])


if __name__ == "__main__":
    unittest.main()
