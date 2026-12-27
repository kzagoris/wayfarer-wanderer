"""Exercise the local test runner in a disposable repository without running the IDE."""
from contextlib import redirect_stdout
from io import StringIO
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPT = Path(__file__).with_name("test.py").resolve()


class RunnerTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.addCleanup(os.chdir, Path.cwd())
        os.chdir(tmp.name)
        Path("tools").mkdir()
        Path("tools/test.py").write_bytes(SCRIPT.read_bytes())
        self.runner = runpy.run_path("tools/test.py")
        self.project = self.runner["PROJECT"]
        self.project.mkdir(parents=True)
        self.results = self.runner["RESULTS"]
        self.output = self.runner["OUTPUT"]
        self.output.mkdir(parents=True)
        self.dll = self.output / "test.dll"
        self.dll.write_bytes(b"one")
        self.git("init", "-q", "-b", "main")
        Path(".gitignore").write_text("artifacts/\n")
        Path("Editor.cs").write_text("class Editor {}")
        (self.project / "ViewsTests.cs").write_text("[Fact] void Open() => new Editor();")
        (self.project / "HelperTests.cs").write_text("class HelperTests { Editor view; }")
        self.git("add", ".")
        self.git("-c", "user.name=Tests", "-c", "user.email=tests@example.invalid",
                 "commit", "-qm", "Initial", "--no-gpg-sign")

    def git(self, *args):
        subprocess.run(["git", *args], check=True)

    def invoke(self, *args):
        out = StringIO()
        with patch.object(sys, "argv", ["test.py", *args]), redirect_stdout(out):
            self.runner["main"]()
        return out.getvalue()

    def test_branch_index_worktree_and_untracked(self):
        self.git("switch", "-qc", "feature")
        Path("Editor.cs").write_text("partial class Editor {}")
        self.git("-c", "user.name=Tests", "-c", "user.email=tests@example.invalid",
                 "commit", "-qam", "Edit", "--no-gpg-sign")
        (self.project / "StagedTests.cs").write_text("[Theory]")
        self.git("add", ".")
        (self.project / "NewTests.cs").write_text("[AvaloniaFact]")
        (self.project / "ViewsTests.cs").write_text("[Fact] void Test() => new Editor();")
        output = self.invoke("affected", "--dry-run", "--class", "JvmDebugTests")
        for name in ("Views", "New", "Staged", "JvmDebug", "NoPassengerInUi"):
            self.assertIn(f".{name}Tests.", output)
        self.assertNotIn("HelperTests", output)
        self.assertNotIn("Category", output)
        Path("Editor.cs").unlink()
        self.assertIn("Category!=JVM", self.invoke("affected", "--dry-run"))

    def test_empty_or_unknown_uses_fast(self):
        self.assertIn("Category!=JVM", self.invoke("affected", "--dry-run"))
        Path("unknown.cs").touch()
        self.assertIn("Category!=JVM", self.invoke("affected", "--dry-run"))
        self.assertNotIn("--filter", self.invoke("full", "--dry-run"))

    def test_lock_rejects_overlap_and_releases(self):
        lock = self.runner["exclusive"]
        path = Path(".git/wayfarer-full.lock")
        with lock(path), self.assertRaises(SystemExit):
            self.invoke("full")
        with lock(path):
            pass

    def fake_dotnet(self, command, **kwargs):
        if command[1] == "test":
            trx = self.results / command[-1].split("=")[1]
            trx.write_text('<TestRun><ResultSummary outcome="Completed"/>'
                           '<UnitTestResult testName="N.NoPassengerInUiTests.Guard" outcome="Passed"/>'
                           '<UnitTestResult testName="N.OptionalTests.Picture" outcome="NotExecuted"/></TestRun>')
        return subprocess.CompletedProcess(command, 0)

    def test_skipped_inference_is_reported_but_explicit_skip_fails(self):
        with patch.object(subprocess, "run", self.fake_dotnet):
            (self.project / "OptionalTests.cs").write_text("[Fact]")
            self.assertIn("All cases skipped", self.invoke("affected"))
            with self.assertRaises(SystemExit):
                self.invoke("fast", "--class", "OptionalTests")
            with self.assertRaises(SystemExit):
                self.invoke("fast", "--class", "MissingTests")

    def test_only_plain_fast_reuses_a_stable_full_pass(self):
        with patch.object(subprocess, "run", self.fake_dotnet):
            for change in (lambda: self.dll.write_bytes(b"two"),
                           lambda: Path("Editor.cs").write_text("class Editor2 {}"),
                           lambda: os.utime(self.results / "full.pass", (1, 1))):
                self.invoke("full")
                self.assertIn("Covered", self.invoke("fast"))
                change()
                self.assertNotIn("Covered", self.invoke("fast"))
            self.invoke("full")
            self.assertNotIn("Covered", self.invoke("fast", "--force"))
            self.invoke("full")
            self.assertNotIn("Covered", self.invoke("full"))
            with patch.dict(os.environ, WAYFARER_TEST_TIME_SCALE="9"):
                self.assertNotIn("Covered", self.invoke("fast"))

    def test_parallel_full_run_splits_once_shares_the_lock_and_names_what_did_not_run(self):
        for name in ("NoPassengerInUi", "NewProject", "JavaModel", "Slow", "Quick"):
            (self.project / f"{name}Tests.cs").write_text(f"class {name}Tests {{ [Fact] }}")
        (self.project / "ViewsTests.cs").unlink()
        (self.project / "HelperTests.cs").unlink()
        commands, left_out, failing = [], set(), set()

        def dotnet(command, **kwargs):
            if command[1] != "test":
                return subprocess.CompletedProcess(command, 0)
            commands.append(command)
            given = command[command.index("--filter") + 1]
            names = {p.stem for p in self.project.glob("*Tests.cs")}
            ran = {n for n in names if f"!~.{n}." not in given} if "!~" in given else {n for n in names if f"~.{n}." in given}
            cases = "".join(f'<UnitTestResult testName="N.{n}.Case" duration="00:00:0{9 if n == "SlowTests" else 1}.0" '
                            f'outcome="{"Failed" if n in failing else "Passed"}"/>' for n in sorted(ran - left_out))
            (self.results / command[-1].split("=")[1]).write_text(
                f'<TestRun><ResultSummary outcome="Completed"/>{cases}</TestRun>')
            return subprocess.CompletedProcess(command, int(bool(ran & failing)))

        with patch.object(subprocess, "run", dotnet), patch.dict(self.runner["main"].__globals__, git=lambda *a: (
                ".git" if a[0] == "rev-parse" else "")):
            self.invoke("full", "--parallel", "2")
            filters = [c[c.index("--filter") + 1] for c in commands]
            self.assertEqual(4, len(filters))
            self.assertEqual(1, sum("~.NewProjectTests." in f and "!~" not in f for f in filters))
            self.assertIn("Covered", self.invoke("fast"))
            self.assertIn('"SlowTests": 9.0', Path(".git/wayfarer-test-seconds.json").read_text())
            left_out.add("QuickTests")
            with self.assertRaisesRegex(SystemExit, "QuickTests"):
                self.invoke("full", "--parallel", "2")
            failing.add("SlowTests")
            out = StringIO()
            with self.assertRaises(SystemExit), redirect_stdout(out), patch.object(sys, "argv", ["test.py", "full", "--parallel", "2"]):
                self.runner["main"]()
            self.assertIn("FAILED N.SlowTests.Case", out.getvalue())
            self.assertIn("NOT RUN: QuickTests", out.getvalue())
            left_out.clear()
            self.assertFalse((self.results / "full.pass").exists())
            with self.runner["exclusive"](Path(".git/wayfarer-full.lock")), self.assertRaisesRegex(SystemExit, "Cannot acquire"):
                self.invoke("full", "--parallel")
        with self.assertRaises(SystemExit), patch.object(sys, "stderr", StringIO()):
            self.invoke("fast", "--parallel")

    def test_change_during_build_cannot_certify_stale_binary(self):
        def build(command, **kwargs):
            if command[1] == "build":
                Path("Editor.cs").write_text("class Changed {}")
            return self.fake_dotnet(command, **kwargs)
        with patch.object(subprocess, "run", build):
            self.invoke("full")
            self.assertFalse((self.results / "full.pass").exists())

    def test_failed_run_invalidates_previous_pass(self):
        with patch.object(subprocess, "run", self.fake_dotnet):
            self.invoke("full")
        with patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 1)):
            with self.assertRaises(SystemExit):
                self.invoke("full")
        self.assertFalse((self.results / "full.pass").exists())


if __name__ == "__main__":
    unittest.main()
