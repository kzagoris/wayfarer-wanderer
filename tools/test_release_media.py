"""Run with Pillow installed. Only the encoding check needs FFmpeg."""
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

    def test_interrupted_capture_removes_frames(self):
        folders = []

        def interrupt(command, folder, videos):
            folders.append(Path(folder))
            (Path(folder) / "frame0.png").touch()
            raise KeyboardInterrupt

        main = media["main"]
        with patch.dict(main.__globals__, capture=interrupt, selection=lambda *_: {"example": ("Example", ())}), \
                patch("sys.argv", ["release-media.py"]), self.assertRaises(KeyboardInterrupt):
            main()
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
