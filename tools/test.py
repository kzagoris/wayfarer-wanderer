"""Run Wayfarer's focused, fast or full Debug checks. See docs/development.md."""
import argparse
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager, nullcontext
import ctypes
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PROJECT = Path("tests/WayfarerWanderer.Tests")
RESULTS = Path("artifacts/test-results")
OUTPUT = Path("artifacts/bin/WayfarerWanderer.Tests/debug")
GUARD = "NoPassengerInUiTests"
# These import with Gradle. Two processes that share a Gradle daemon end each other's builds, so a parallel run gives each process
# that takes some of these a Gradle home of its own. Add new ones here.
GRADLE = set("""
BuildJdksTests CompilationModelTests CompilerSettingsTests CoverageRunTests FileOwnerParityTests GeneratedSourcesTests
GradleTaskConfigurationTests JavaProjectionParityTests JvmDebugTests JvmMeasurementTests JvmProcessOwnershipTests
JvmProfilingIntegrationTests JvmRuntimeFoundationTests KotlinClassBridgeTests KotlinCutoverServerTests
KotlinImportTests KotlinModelMeasurementTests KotlinVariantImportTests KotlinVariantTests KotlinWorkspaceModelTests
LanguageServerModelTests LinkedBuildTests LinkedBuildsWindowTests LinkedRunTests
McpLaunchTests McpWorktreeBuildTests MissingJdkBannerTests NewProjectTests ProjectionRebuildTests RealRepositoryChangeTests
RealRepositoryTests ReloadMeasurementTests SetlessModuleTests TestRunAndDebugTests TestWindowUiTests
WorkspaceChangeImportTests WorkspaceImportTests WorkspaceKeysTests WorkspaceQueryTests
""".split())
GRADLE_PARTS = 2
ALONE = {"JavaModelTests"}  # long, and needs no Gradle daemon
# The tests that run what each folder of jvm/ builds.
JVM_FOLDERS = {
    "project-host": {"ProjectHostTests", "WorkspaceImportTests", "KotlinImportTests", "JavaProjectionParityTests"},
    "form-compiler": {"FormCompilerTests"},
    "form-previewer": {"FormPreviewPaneTests", "FormPreviewWireTests"},
    "fxml-previewer": {"FxmlPreviewPaneTests", "FxmlPreviewWireTests"},
    "compose-previewer": {"ComposePreviewPaneTests", "ComposePreviewScanTests"},
    "preview-wire": {"FormPreviewWireTests", "FxmlPreviewWireTests", "ComposePreviewPaneTests"},
}
COMMON = 20  # A type named by more test classes than this is one that they only pass through.
RARE = 10  # A member named by more test classes than this says little about which of them test it.
DECLARATION = re.compile(
    r"^[ \t]*(?:(?:public|internal|private|protected|static|sealed|abstract|override|virtual|async|partial|readonly|const"
    r"|new|required|unsafe|extern|volatile)[ \t]+)+(?:[\w<>\[\]?,.() ]+?[ \t]+)?(\w+)[ \t]*(?:<[^>\n]*>)?[ \t]*(?:[({=;]|$)"
    r"|\b(?:class|struct|interface|enum|record)[ \t]+(\w+)", re.M)
HEAVY = 300  # Seconds of tests, as earlier runs took them, from which a run waits for the computer to be free.


def git(*args):
    with subprocess.Popen(["git", *args], stdout=subprocess.PIPE) as proc:
        data = proc.stdout.read(8 * 1024 * 1024 + 1)
        if len(data) > 8 * 1024 * 1024:
            proc.kill()
            raise SystemExit("Git file list exceeds 8 MiB. Check untracked files.")
        if proc.wait():
            raise SystemExit("Git failed. Check the checkout and --base.")
        return os.fsdecode(data)


def changes(base):
    start = git("merge-base", "HEAD", "--", base).strip()
    tracked = git("diff", "--no-renames", "--name-only", "-z", start, "--")
    new = git("ls-files", "-zo", "--exclude-standard")
    return [Path(p) for p in (tracked + new).split("\0") if p]


def test_sources():
    remaining = 32 * 1024 * 1024
    for path in PROJECT.rglob("*Tests.cs"):
        if not re.fullmatch(r"[A-Za-z_]\w*", path.stem):
            continue
        if not path.is_file() or path.resolve() != ROOT / path:
            raise SystemExit(f"Cannot safely scan {path}. Run fast or full.")
        with path.open("rb") as source:
            data = source.read(min(remaining, 1024 * 1024) + 1)
        remaining -= len(data)
        if remaining < 0 or len(data) > 1024 * 1024:
            raise SystemExit("Test source scan exceeds limit. Run fast or full.")
        body = data.decode("utf-8-sig")
        if re.search(r"\[\w*(Fact|Theory)\b", body):
            yield path.stem, body


def select(paths, classes):
    """Match edited files to the test classes for them. What matches none is returned too: it takes the fast suite."""
    words = {name: set(re.findall(r"\w+", body)) for name, body in classes.items()}
    uses = Counter(word for found in words.values() for word in found)
    selected, unmatched = set(), []
    for path in paths:
        parts = path.parts
        if (path.suffix in (".md", ".rst") or parts[0] in ("docs", "site", ".claude", ".github")
                # A translation is no test's: the English text, in the .resx, is what tests read.
                or path.suffix == ".xlf"):
            continue
        if not path.is_file() or path.is_symlink():
            unmatched.append(path)
            continue
        matches = set()
        symbol = path.name.split(".")[0]
        if parts[0] == "tools":
            # Release and import scripts are run by no test, unless one names them.
            selected.update(name for name, body in classes.items() if path.name in body)
            continue
        if parts[:2] == ("tests", "fixtures"):
            folder = re.escape(parts[3] if len(parts) > 4 else parts[2])  # tests/fixtures/jvm/<name>/…
            matches = {name for name, body in classes.items() if re.search(rf"[\"/\\]{folder}[\"/\\]", body)}
        elif parts[0] == "jvm":
            if path.suffix in (".java", ".kt"):
                matches = {name for name in classes if symbol in words[name]}
            matches |= JVM_FOLDERS.get(parts[1], set()) & classes.keys()
        elif path.suffix == ".cs":
            if path.is_relative_to(PROJECT) and path.stem in classes:
                matches = {path.stem}
            elif path.name.count(".") > 1 and uses[symbol] > COMMON:
                # One part of a type that much of the suite opens, as EditorWindow.Tabs.cs: the tests of that part.
                part = path.name.split(".")[1]
                matches = declared_in(path, words, uses) | {
                    name for name in classes if part.rstrip("s") in name.removesuffix("Tests")}
                if matches:
                    matches |= {symbol + "Tests"} & classes.keys()
            else:
                matches = {name for name in classes if name in (symbol, symbol + "Tests") or symbol in words[name]}
                matches = matches or declared_in(path, words, uses)
        selected.update(matches)
        if not matches:
            unmatched.append(path)
    return selected, unmatched


def declared_in(path, words, uses):
    """The test classes that name a type or member declared in a file, leaving out names that many tests use."""
    with path.open("rb") as source:
        body = source.read(1024 * 1024 + 1)
    if len(body) > 1024 * 1024:
        return set()
    names = {name for found in DECLARATION.findall(body.decode("utf-8-sig", "replace")) for name in found if name}
    names = {name for name in names if uses[name] <= RARE}
    return {name for name, found in words.items() if found & names}


def test_filter(names, fast):
    terms = ["Category!=JVM"] if fast else []
    terms.extend(f"FullyQualifiedName~.{name}." for name in sorted(names))
    return "|".join(terms)


def split(classes, seconds, count, whole=True):
    """The filters of the processes that need a Gradle home of their own, and those of the others. In a whole run the last takes
    every test not in another, so none is dropped."""
    def balanced(names, count):
        load, bins = [0.0] * count, [[] for _ in range(count)]
        for name in sorted(names, key=lambda n: (-seconds.get(n, 5), n)):
            at = load.index(min(load))
            bins[at].append(name)
            load[at] += seconds.get(name, 5)
        return bins

    gradle = [g for g in balanced(GRADLE & set(classes), GRADLE_PARTS) if g]
    bins = balanced(set(classes) - GRADLE - ALONE, count)
    others = [g for g in (ALONE & set(classes), *(bins[:-1] if whole else bins)) if g]
    if not whole:
        return [test_filter(g, False) for g in gradle], [test_filter(g, False) for g in others]
    groups = gradle + others
    rest = "&".join(f"FullyQualifiedName!~.{name}." for name in sorted(set().union(*groups)))
    return [test_filter(g, False) for g in gradle], [test_filter(g, False) for g in others] + [rest]


def gradle_home(part):
    """A Gradle home that shares the user's downloads and caches but has its own daemons. It stands beside the user's, not in the
    checkout, where a tool that removes the worktree could follow its links."""
    real = Path(os.environ.get("GRADLE_USER_HOME") or Path.home() / ".gradle").resolve()
    homes = real.with_name(f"{real.name}-wayfarer-tests")
    homes.mkdir(mode=0o700, parents=True, exist_ok=True)
    homes.chmod(0o700)
    home = homes / str(part)
    home.mkdir(mode=0o700, exist_ok=True)
    for name in ("caches", "wrapper", "native", "jdks", "android", "init.d"):
        (real / name).mkdir(parents=True, exist_ok=True)
        if not os.path.lexists(home / name):
            if os.name == "nt":
                import _winapi
                _winapi.CreateJunction(str(real / name), str(home / name))
            else:
                (home / name).symlink_to(real / name, target_is_directory=True)
    kept = real / "gradle.properties"
    # Later lines win. A daemon that a test leaves idle goes after ten minutes, not three hours.
    # The user's file may hold credentials, so the copy is made anew, for its owner alone.
    copy = home / "gradle.properties"
    copy.unlink(missing_ok=True)
    with os.fdopen(os.open(copy, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w", encoding="latin-1") as out:
        out.write((kept.read_text("latin-1") + "\n" if kept.is_file() else "") + "org.gradle.daemon.idletimeout=600000\n")
    return home


def class_name(result):
    return result.get("testName", "").split("(")[0].rpartition(".")[0].rpartition(".")[2]


def run_parallel(command, gradle, others, seconds, times, expected, mode):
    """Run each group in a process of its own, print its failures and keep how long each class took."""
    groups = gradle + others
    homes = [gradle_home(at) for at in range(len(gradle))]

    def run(part):
        at, group = part
        # Side by side everything is slower: only what never comes reaches a test's limit (docs/development.md).
        env = {"WAYFARER_TEST_TIME_SCALE": "2.5"} | os.environ | ({"GRADLE_USER_HOME": str(homes[at])} if at < len(homes) else {})
        with (RESULTS / f"{mode}-part{at}.log").open("wb") as log:
            return subprocess.run(command + ["--filter", group, "--results-directory", str(RESULTS),
                                             "--logger", f"trx;LogFileName={mode}-part{at}.trx"],
                                  stdout=log, stderr=subprocess.STDOUT, env=env).returncode

    with ThreadPoolExecutor(len(groups)) as pool:
        codes = list(pool.map(run, enumerate(groups)))
    reports, took = [], {}
    for at, code in enumerate(codes):
        trx = RESULTS / f"{mode}-part{at}.trx"
        print(f"part {at}: exit {code}. Log in {trx.with_suffix('.log')}")
        if not trx.is_file():
            code = codes[at] = code or 1
            continue
        reports.append(trx)
        for case in ET.parse(trx).iterfind(".//{*}UnitTestResult"):
            hours, minutes, secs = (case.get("duration") or "0:0:0").split(":")
            name = class_name(case)
            took[name] = took.get(name, 0) + int(hours) * 3600 + int(minutes) * 60 + float(secs)
            if case.get("outcome") not in {"Passed", "NotExecuted"}:
                message = " ".join((case.findtext(".//{*}Message") or "").split())
                print(f"  FAILED {case.get('testName')[:200]}\n    {message[:400]}")
    if lost := expected - took.keys():
        print("NOT RUN:", ", ".join(sorted(lost)))
    times.write_text(json.dumps(seconds | took))
    return next((code for code in codes if code), 0), reports


def locked(handle):
    try:
        handle.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return True
    except OSError:
        return False


@contextmanager
def exclusive(path, wait=0, doing=""):
    """Hold a lock, waiting up to so many seconds for it. The OS releases it even when a runner exits abnormally."""
    owner, deadline, told = path.with_suffix(".owner"), time.monotonic() + wait, False
    with path.open("a+b") as handle:
        while not locked(handle):
            holder = owner.read_text("utf-8")[:300] if owner.is_file() else "another test run"
            if time.monotonic() >= deadline:
                raise SystemExit(f"Cannot acquire {path}. It is held by {holder}.")
            if not told:
                print(f"Waiting up to {wait / 60:.0f} min for {holder}.", flush=True)
                told = True
            time.sleep(min(5, max(0.1, deadline - time.monotonic())))
        if doing:
            owner.write_text(doing, "utf-8")
        try:
            yield
        finally:
            if doing:
                owner.unlink(missing_ok=True)


def free_gb():
    """The memory that programs can still take, or None where it is not known."""
    if os.name == "nt":
        class Status(ctypes.Structure):
            _fields_ = [("length", ctypes.c_ulong), ("load", ctypes.c_ulong),
                        *((name, ctypes.c_ulonglong) for name in
                          ("total", "free", "page_total", "page_free", "virtual_total", "virtual_free", "extended"))]
        status = Status(length=ctypes.sizeof(Status))
        return status.free / 2**30 if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)) else None
    try:
        with open("/proc/meminfo", encoding="ascii") as lines:
            found = re.search(r"MemAvailable:\s+(\d+) kB", lines.read(65536))
        return int(found[1]) / 2**20 if found else None
    except OSError:
        return None


def await_memory(needed, wait):
    deadline, told = time.monotonic() + wait, False
    while (free := free_gb()) is not None and free < needed:
        if time.monotonic() >= deadline:
            raise SystemExit(f"Only {free:.1f} GB of memory is free, and this run needs {needed:g}. Close other programs, or "
                             "give a lower --min-free.")
        if not told:
            print(f"Waiting up to {wait / 60:.0f} min for {needed:g} GB of free memory. {free:.1f} GB is free now.", flush=True)
            told = True
        time.sleep(min(10, max(0.1, deadline - time.monotonic())))


def fingerprint(build=False):
    """Only reuse a local full result for this checkout, build and environment."""
    digest = hashlib.sha256()
    paths = sorted(OUTPUT.rglob("*")) if build else sorted(
        Path(p) for p in git("ls-files", "-zco", "--exclude-standard").split("\0") if p)
    for path in paths:
        try:
            info = path.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISDIR(info.st_mode):
            continue
        digest.update(os.fsencode(str(path)) + b"\0")
        digest.update(f"{info.st_mode}:{info.st_size}\0".encode())
        if stat.S_ISLNK(info.st_mode):
            digest.update(os.fsencode(os.readlink(path)))
        elif stat.S_ISREG(info.st_mode):
            if not path.resolve().is_relative_to(ROOT):
                raise SystemExit(f"Cannot fingerprint external input {path}")
            with path.open("rb") as stream:
                for block in iter(lambda: stream.read(1024 * 1024), b""):
                    digest.update(block)
    for key in sorted(os.environ):
        if key.startswith(("WAYFARER_", "JAVA", "JDK", "DOTNET_", "GRADLE_", "MAVEN_")) or key == "PATH":
            digest.update(os.fsencode(key + "=" + os.environ[key]) + b"\0")
    return digest.hexdigest()


def verify(reports, required, inferred=()):
    cases, outputs, completed = [], [], True
    for trx in reports:
        if trx.stat().st_size > 64 * 1024 * 1024:
            raise SystemExit(f"TRX exceeds 64 MiB. Inspect {trx}.")
        root = ET.parse(trx)
        summary = root.find(".//{*}ResultSummary")
        completed &= summary is not None and summary.get("outcome") == "Completed"
        cases.extend(root.findall(".//{*}UnitTestResult"))
        outputs.extend(root.findall(".//{*}StdOut"))
    passed = {class_name(r) for r in cases if r.get("outcome") == "Passed"}
    missing = required - passed
    missing.update(set(inferred) - {class_name(r) for r in cases})
    if not passed or missing or not completed or any(
            r.get("outcome") not in {"Passed", "NotExecuted"} for r in cases):
        raise SystemExit(f"Invalid test result {', '.join(map(str, reports))}. Missing required results: {missing}")
    for name in sorted(set(inferred) - passed):
        print(f"All cases skipped in {name}")
    for result in sorted(cases, key=lambda r: r.get("duration", ""), reverse=True)[:5]:
        print(result.get("duration"), result.get("testName")[:140])
    starts = [int(ms) for output in outputs
              for ms in re.findall(r"JDT LS startup (\d+) ms", output.text or "")]
    if starts:
        print(f"Java model fixture: {len(starts)} JDT LS starts, {sum(starts)/1000:.1f}s total")


def failures(reports, expected):
    """The tests that failed and the classes to run again, or None where a report does not tell of every test."""
    failed, ran = set(), set()
    for trx in reports:
        if not trx.is_file() or trx.stat().st_size > 64 * 1024 * 1024:
            return None
        root = ET.parse(trx)
        for info in root.iterfind(".//{*}RunInfo/{*}Text"):
            text = (info.text or "").strip()
            if not text.startswith("[xUnit.net") and re.search(r"run (was )?aborted|process crashed|inactivity time", text, re.I):
                return None
        for case in root.iterfind(".//{*}UnitTestResult"):
            ran.add(class_name(case))
            if case.get("outcome") not in {"Passed", "NotExecuted"}:
                failed.add(case.get("testName"))
    classes = {name.split("(")[0].rpartition(".")[0].rpartition(".")[2] for name in failed} | (expected - ran)
    return (sorted(failed), sorted(classes)) if classes else None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=["affected", "only", "failed", "fast", "full"],
                        help="only: the classes given; failed: those that failed in the last full run here")
    parser.add_argument("--base", default="main", help="compare affected files with the merge base")
    parser.add_argument("--class", dest="names", action="append", default=[], help="include a test class")
    parser.add_argument("--force", action="store_true", help="run fast even after a matching full pass")
    parser.add_argument("--dry-run", action="store_true", help="print selection without building or testing")
    parser.add_argument("--parallel", type=int, nargs="?", const=5, metavar="N",
                        help="split full or only over N processes, with the Gradle tests in two more and the Java model tests in another")
    parser.add_argument("--wait", type=float, default=90, metavar="MIN",
                        help="minutes that a heavy run waits for another, and for free memory (90)")
    parser.add_argument("--min-free", type=float, metavar="GB",
                        help="free memory that a heavy run waits for (8 with --parallel, else 4)")
    args = parser.parse_args()
    if args.parallel is not None and (args.mode not in ("full", "only") or args.parallel < 1):
        parser.error("--parallel takes a positive number and goes with full or only")
    os.chdir(ROOT)
    full = args.mode == "full"
    fast = args.mode == "fast"
    names = set(args.names)
    if any(not re.fullmatch(r"[A-Za-z_]\w*", name) for name in names):
        parser.error("Use simple class names")
    if args.mode == "only" and not names:
        parser.error("only needs --class")
    common = Path(git("rev-parse", "--git-common-dir").strip())
    shared, times = common / "wayfarer-full.lock", common / "wayfarer-test-seconds.json"
    record = RESULTS / "full.failed"
    picked, last = set(), None
    if args.mode == "affected":
        paths = changes(args.base)
        picked, unmatched = select(paths, dict(test_sources()))
        fast = bool(unmatched) or not paths
        if unmatched:
            print(f"The fast suite is added for {len(unmatched)} files that match no test:",
                  ", ".join(p.as_posix() for p in unmatched[:10]))
    elif args.mode == "failed":
        if not record.is_file():
            raise SystemExit("No full run in this checkout ended with failures that can be run again. Run full.")
        last = json.loads(record.read_text("utf-8"))
        names |= set(last["classes"])
    command = ["dotnet", "test", str(PROJECT), "-c", "Debug", "--no-build"]
    if not full:
        command.extend(["--filter", test_filter(names | picked | {GUARD}, fast)])
    seconds = json.loads(times.read_text()) if times.is_file() else {}
    load = sum(seconds.get(name, 5) for name in names | picked)
    heavy = full or fast or args.parallel is not None or load > HEAVY
    print("Selected:", command[-1] if not full else "full suite", flush=True)
    if not (full or fast):
        print(f"About {load:.0f} s of tests in {len(names | picked)} classes, as earlier runs took them.")
    if args.dry_run:
        return

    RESULTS.mkdir(parents=True, exist_ok=True)
    wait = max(0, args.wait) * 60
    with exclusive(RESULTS / "runner.lock"), exclusive(
            shared, wait, f"{args.mode} in {ROOT.name} since {time.strftime('%H:%M')}") if heavy else nullcontext():
        if heavy:
            await_memory(args.min_free if args.min_free is not None else 8 if args.parallel else 4, wait)
        stamp = RESULTS / "full.pass"
        reuse = (args.mode == "fast" and not args.force and not names
                 and stamp.is_file() and any(RESULTS.glob("full*.trx"))
                 and 0 <= time.time() - stamp.stat().st_mtime < 3600)
        if not reuse:
            stamp.unlink(missing_ok=True)
        source = fingerprint() if full or reuse or last else None
        subprocess.run(["dotnet", "build", "WayfarerWanderer.slnx", "-c", "Debug",
                        "-p:RestoreLockedMode=true", f"-p:RestoreConfigFile={ROOT / 'vendor/passenger/nuget.config'}"],
                       check=True)
        key = source + fingerprint(build=True) if source else None
        if (reuse and stamp.stat().st_size == 128 and stamp.read_bytes() == key.encode()
                and fingerprint() == source):
            print("Covered by the last full run. Use --force to rerun.")
            return
        stamp.unlink(missing_ok=True)
        trx = RESULTS / f"{args.mode}.trx"
        for old in [trx, *RESULTS.glob(f"{args.mode}-part*.trx"), *([record] if full else [])]:
            old.unlink(missing_ok=True)
        if full:
            # Files named after a class that they hold; a part of a class in a file of its own is found by the last group.
            picked = {name for name, body in test_sources() if re.search(rf"\bclass {name}\b", body)}
        started = time.monotonic()
        if args.parallel:
            chosen = picked if full else names | {GUARD}
            code, reports = run_parallel(command[:6], *split(chosen, seconds, args.parallel, full), seconds, times,
                                         chosen, args.mode)
        else:
            code, reports = subprocess.run(command + ["--results-directory", str(RESULTS),
                                                      "--logger", f"trx;LogFileName={trx.name}"]).returncode, [trx]
        print(f"{args.mode} elapsed {time.monotonic()-started:.1f}s. Results in {', '.join(map(str, reports))}")
        parts = sum(map(len, split(picked, seconds, args.parallel))) if full and args.parallel else 1
        if code and full and len(reports) == parts and (found := failures(reports, picked)):
            record.write_text(json.dumps({"key": key, "tests": found[0], "classes": found[1]}), "utf-8")
            print(f"Run test.py failed to run only the {len(found[1])} classes that failed or did not run.")
        if code:
            raise SystemExit(code)
        verify(reports, names | {GUARD}, picked)
        if full and fingerprint() + fingerprint(build=True) == key:
            stamp.write_text(key)
        elif last and last["key"] == key and fingerprint() + fingerprint(build=True) == key:
            stamp.write_text(key)
            record.unlink()
            print("The code is as it was, so the full run now counts as passed. These failed in it and passed now:",
                  *last["tests"], sep="\n  ")
        elif last:
            print("The code has changed since that full run, so a full run is still needed.")


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
