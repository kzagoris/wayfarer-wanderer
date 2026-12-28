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
        memory = patch.dict(self.runner["main"].__globals__, free_gb=lambda: 99)
        memory.start()
        gradle = patch.dict(os.environ, GRADLE_USER_HOME=str(Path("gradle-of-user").resolve()))
        gradle.start()
        self.addCleanup(gradle.stop)
        self.addCleanup(memory.stop)
        self.project = self.runner["PROJECT"]
        self.project.mkdir(parents=True)
        self.results = self.runner["RESULTS"]
        self.output = self.runner["OUTPUT"]
        self.output.mkdir(parents=True)
        self.dll = self.output / "test.dll"
        self.dll.write_bytes(b"one")
        self.git("init", "-q", "-b", "main")
        Path(".gitignore").write_text("artifacts/\ngradle-of-user*/\n")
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
        with lock(path, doing="full in elsewhere"):
            for args in (["full"], ["fast"]):
                with self.assertRaisesRegex(SystemExit, "held by full in elsewhere"):
                    self.invoke(*args, "--wait", "0")
        with lock(path):
            pass
        self.assertFalse(path.with_suffix(".owner").exists())

    def test_a_heavy_run_waits_for_the_lock_and_a_light_one_does_not(self):
        lock, path = self.runner["exclusive"], Path(".git/wayfarer-full.lock")
        held = lock(path)
        held.__enter__()
        sleeps = []

        def sleep(seconds):
            sleeps.append(seconds)
            held.__exit__(None, None, None)

        with patch.object(subprocess, "run", self.fake_dotnet), patch("time.sleep", sleep):
            self.invoke("only", "--class", "NoPassengerInUiTests")
            self.assertEqual([], sleeps)
            self.assertIn("Waiting up to 90 min", self.invoke("fast"))
        self.assertEqual(1, len(sleeps))
        Path(".git/wayfarer-test-seconds.json").write_text('{"NoPassengerInUiTests": 900}')
        with lock(path), self.assertRaisesRegex(SystemExit, "Cannot acquire"):
            self.invoke("only", "--class", "NoPassengerInUiTests", "--wait", "0")

    def test_a_heavy_run_waits_for_free_memory(self):
        free = [3, 3, 5]
        with patch.dict(self.runner["main"].__globals__, free_gb=lambda: free.pop(0)), patch("time.sleep"), \
                patch.object(subprocess, "run", self.fake_dotnet):
            self.assertIn("for 4 GB of free memory", self.invoke("fast"))
            free[:] = [3]
            with self.assertRaisesRegex(SystemExit, "Only 3.0 GB"):
                self.invoke("fast", "--wait", "0")
            free[:] = [3]
            self.invoke("fast", "--min-free", "2")

    def test_part_of_a_common_type_takes_the_tests_of_that_part(self):
        body = "partial class Window\n{{\n    internal void {0}() {{ }}\n}}"
        Path("Window.Tabs.cs").write_text(body.format("CloseTab"))
        Path("Window.Odd.cs").write_text(body.format("Unheard"))
        Path("Window.Tests.cs").write_text(body.format("Unheard"))
        Path("Text.de.xlf").touch()
        Path("Hidden.cs").write_text("public sealed class Buried { }")
        for at in range(25):
            (self.project / f"Use{at}Tests.cs").write_text("[Fact] Window w;" + (" w.CloseTab();" if at == 3 else ""))
        (self.project / "WindowTests.cs").write_text("[Fact] Window w;")
        (self.project / "TabRowTests.cs").write_text("[Fact] void X();")
        (self.project / "DeepTests.cs").write_text("[Fact] new Buried();")
        classes = dict(self.runner["test_sources"]())
        select = lambda *names: self.runner["select"]([Path(n) for n in names], classes)
        self.assertEqual(({"Use3Tests", "TabRowTests", "WindowTests"}, []), select("Window.Tabs.cs", "Text.de.xlf"))
        self.assertEqual((set(), [Path("Window.Odd.cs")]), select("Window.Odd.cs"))
        self.assertEqual((set(), [Path("Window.Tests.cs")]), select("Window.Tests.cs"))
        self.assertEqual(({"DeepTests"}, []), select("Hidden.cs"))

    def test_fixtures_and_jvm_sources_take_the_tests_that_use_them(self):
        files = [Path("tests/fixtures/jvm/shop/src/A.java"), Path("jvm/project-host/host/Reader.java"), Path("jvm/odd/B.java")]
        for path in files:
            path.parent.mkdir(parents=True)
            path.touch()
        (self.project / "ShopTests.cs").write_text('[Fact] Open("shop");')
        (self.project / "ProjectHostTests.cs").write_text("[Fact] void X();")
        classes = dict(self.runner["test_sources"]())
        self.assertEqual(({"ShopTests", "ProjectHostTests"}, files[2:]), self.runner["select"](files, classes))

    def test_failed_reruns_the_classes_and_certifies_only_the_same_code(self):
        failing, asked, note = {"ViewsTests"}, [], ""

        def dotnet(command, **kwargs):
            if command[1] != "test":
                return subprocess.CompletedProcess(command, 0)
            asked.append(command)
            bad = failing if "--filter" not in command or "ViewsTests" in command[command.index("--filter") + 1] else set()
            cases = "".join(f'<UnitTestResult testName="N.{n}.Case(a: 1.5)" outcome="{"Failed" if n in bad else "Passed"}"/>'
                            for n in ("NoPassengerInUiTests", "ViewsTests", "HelperTests"))
            (self.results / command[-1].split("=")[1]).write_text(
                f'<TestRun><ResultSummary outcome="{"Failed" if bad else "Completed"}"><RunInfos><RunInfo><Text>{note}</Text>'
                f'</RunInfo></RunInfos></ResultSummary>{cases}</TestRun>')
            return subprocess.CompletedProcess(command, int(bool(bad)))

        stamp = self.results / "full.pass"
        with patch.object(subprocess, "run", dotnet), patch.dict(self.runner["main"].__globals__, git=lambda *a: (
                ".git" if a[0] == "rev-parse" else "Editor.cs\0")):
            with self.assertRaisesRegex(SystemExit, "No full run"):
                self.invoke("failed")
            with self.assertRaises(SystemExit):
                self.invoke("full")
            with self.assertRaises(SystemExit):
                self.invoke("failed")
            self.assertFalse(stamp.exists())
            failing.clear()
            self.assertIn("now counts as passed", self.invoke("failed"))
            given = asked[-1][asked[-1].index("--filter") + 1]
            self.assertIn(".ViewsTests.", given)
            self.assertNotIn(".HelperTests.", given)
            self.assertIn("Covered", self.invoke("fast"))
            failing.add("ViewsTests")
            with self.assertRaises(SystemExit):
                self.invoke("full")
            failing.clear()
            Path("Editor.cs").write_text("class Fixed {}")
            self.assertIn("a full run is still needed", self.invoke("failed"))
            self.assertFalse(stamp.exists())
            failing.add("ViewsTests")
            note = "Test Run Aborted."
            with self.assertRaises(SystemExit):
                self.invoke("full")
            with self.assertRaisesRegex(SystemExit, "No full run"):
                self.invoke("failed")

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

    def test_each_gradle_process_has_daemons_of_its_own_and_the_users_caches(self):
        real = Path(os.environ["GRADLE_USER_HOME"])
        real.mkdir()
        (real / "gradle.properties").write_text("org.gradle.jvmargs=-Xmx1g")
        gradle, others = self.runner["split"](self.runner["GRADLE"] | {"QuickTests"}, {}, 1, False)
        self.assertEqual((2, 1), (len(gradle), len(others)))
        self.assertEqual(sorted(self.runner["GRADLE"]), sorted(n for g in gradle for n in self.runner["re"].findall(r"~\.(\w+)\.", g)))
        homes = [self.runner["gradle_home"](part) for part in (0, 1, 1)]
        self.assertEqual(homes[1], homes[2])
        (homes[0] / "caches" / "kept").write_text("jar")
        self.assertEqual("jar", (homes[1] / "caches" / "kept").read_text())
        (homes[0] / "daemon").mkdir()
        self.assertFalse((homes[1] / "daemon").exists() or (real / "daemon").exists())
        self.assertIn("-Xmx1g\n", (homes[0] / "gradle.properties").read_text())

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
                self.invoke("full", "--parallel", "--wait", "0")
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
