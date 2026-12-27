"""Run Wayfarer's focused, fast or full Debug checks. See docs/development.md."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager, nullcontext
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
# These import with Gradle and share its daemon, so a parallel run keeps them in one process. Add new ones here.
GRADLE = set("""
BuildJdksTests CompilationModelTests CompilerSettingsTests FileOwnerParityTests GeneratedSourcesTests
GradleTaskConfigurationTests JavaProjectionParityTests JvmDebugTests JvmMeasurementTests JvmProcessOwnershipTests
JvmProfilingIntegrationTests JvmRuntimeFoundationTests KotlinClassBridgeTests KotlinCutoverServerTests
KotlinImportTests KotlinModelMeasurementTests KotlinVariantImportTests KotlinVariantTests KotlinWorkspaceModelTests
LanguageServerModelTests LaunchCommandParityTests LinkedBuildTests LinkedBuildsWindowTests LinkedRunTests
McpLaunchTests MissingJdkBannerTests NewProjectTests ProjectionRebuildTests RealRepositoryChangeTests
RealRepositoryTests ReloadMeasurementTests SetlessModuleTests TestRunAndDebugTests TestWindowUiTests
WorkspaceChangeImportTests WorkspaceImportTests WorkspaceKeysTests WorkspaceQueryTests
""".split())
ALONE = {"JavaModelTests"}  # long, and needs no Gradle daemon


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
    """Match edited tests and production types referenced directly by tests."""
    selected = set()
    broad = not paths
    for path in paths:
        if path.suffix in (".md", ".rst"):
            continue
        if path.suffix != ".cs" or not path.is_file() or path.is_symlink():
            broad = True
            continue
        matches = set()
        symbol = path.name.split(".")[0]
        if path.is_relative_to(PROJECT) and path.stem in classes:
            matches.add(path.stem)
        elif re.fullmatch(r"[A-Za-z_]\w*", symbol):
            for name, body in classes.items():
                if name == symbol or name == symbol + "Tests" or re.search(r"\b" + symbol + r"\b", body):
                    matches.add(name)
        selected.update(matches)
        broad |= not matches
    return selected, broad or not selected


def test_filter(names, fast):
    terms = ["Category!=JVM"] if fast else []
    terms.extend(f"FullyQualifiedName~.{name}." for name in sorted(names))
    return "|".join(terms)


def split(classes, seconds, count):
    """One filter for each process. The last takes every test not in another, so none is dropped."""
    load, bins = [0.0] * count, [[] for _ in range(count)]
    for name in sorted(set(classes) - GRADLE - ALONE, key=lambda n: (-seconds.get(n, 5), n)):
        at = load.index(min(load))
        bins[at].append(name)
        load[at] += seconds.get(name, 5)
    groups = [g for g in (GRADLE & set(classes), ALONE & set(classes), *bins[:-1]) if g]
    rest = "&".join(f"FullyQualifiedName!~.{name}." for name in sorted(set().union(*groups)))
    return [test_filter(g, False) for g in groups] + [rest]


def class_name(result):
    return result.get("testName", "").split("(")[0].rpartition(".")[0].rpartition(".")[2]


def run_parallel(command, groups, seconds, times, expected):
    """Run each group in a process of its own, print its failures and keep how long each class took."""
    def run(part):
        at, group = part
        with (RESULTS / f"full-part{at}.log").open("wb") as log:
            return subprocess.run(command + ["--filter", group, "--results-directory", str(RESULTS),
                                             "--logger", f"trx;LogFileName=full-part{at}.trx"],
                                  stdout=log, stderr=subprocess.STDOUT).returncode

    with ThreadPoolExecutor(len(groups)) as pool:
        codes = list(pool.map(run, enumerate(groups)))
    reports, took = [], {}
    for at, code in enumerate(codes):
        trx = RESULTS / f"full-part{at}.trx"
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


@contextmanager
def exclusive(path):
    # The OS releases this lock even when a runner exits abnormally.
    with path.open("a+b") as handle:
        handle.seek(0)
        try:
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as error:
            raise SystemExit(f"Cannot acquire {path}. Check for another test run. {error}") from error
        yield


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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=["affected", "fast", "full"])
    parser.add_argument("--base", default="main", help="compare affected files with the merge base")
    parser.add_argument("--class", dest="names", action="append", default=[], help="include a test class")
    parser.add_argument("--force", action="store_true", help="run fast even after a matching full pass")
    parser.add_argument("--dry-run", action="store_true", help="print selection without building or testing")
    parser.add_argument("--parallel", type=int, nargs="?", const=5, metavar="N",
                        help="split a full run over N processes, with the Gradle and Java model tests in two more")
    args = parser.parse_args()
    if args.parallel is not None and (args.mode != "full" or args.parallel < 1):
        parser.error("--parallel takes a positive number and goes with full")
    os.chdir(ROOT)
    full = args.mode == "full"
    fast = args.mode == "fast"
    names = set(args.names)
    if any(not re.fullmatch(r"[A-Za-z_]\w*", name) for name in names):
        parser.error("Use simple class names")
    picked = set()
    if args.mode == "affected":
        picked, fast = select(changes(args.base), dict(test_sources()))
    command = ["dotnet", "test", str(PROJECT), "-c", "Debug", "--no-build"]
    if not full:
        command.extend(["--filter", test_filter(names | picked | {GUARD}, fast)])
    print("Selected:", command[-1] if not full else "full suite", flush=True)
    if args.dry_run:
        return

    RESULTS.mkdir(parents=True, exist_ok=True)
    common = Path(git("rev-parse", "--git-common-dir").strip())
    shared, times = common / "wayfarer-full.lock", common / "wayfarer-test-seconds.json"
    with exclusive(RESULTS / "runner.lock"), exclusive(shared) if full else nullcontext():
        stamp = RESULTS / "full.pass"
        reuse = (args.mode == "fast" and not args.force and not names
                 and stamp.is_file() and any(RESULTS.glob("full*.trx"))
                 and 0 <= time.time() - stamp.stat().st_mtime < 3600)
        if not reuse:
            stamp.unlink(missing_ok=True)
        source = fingerprint() if full or reuse else None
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
        for old in [trx, *(RESULTS.glob("full-part*.trx") if full else ())]:
            old.unlink(missing_ok=True)
        if args.parallel:
            # Files named after a class that they hold; a part of a class in a file of its own is found by the last group.
            picked = {name for name, body in test_sources() if re.search(rf"\bclass {name}\b", body)}
            seconds = json.loads(times.read_text()) if times.is_file() else {}
            groups = split(picked, seconds, args.parallel)
        started = time.monotonic()
        if args.parallel:
            code, reports = run_parallel(command, groups, seconds, times, picked)
        else:
            code, reports = subprocess.run(command + ["--results-directory", str(RESULTS),
                                                      "--logger", f"trx;LogFileName={trx.name}"]).returncode, [trx]
        print(f"{args.mode} elapsed {time.monotonic()-started:.1f}s. Results in {', '.join(map(str, reports))}")
        if code:
            raise SystemExit(code)
        verify(reports, names | {GUARD}, picked)
        if full and fingerprint() + fingerprint(build=True) == key:
            stamp.write_text(key)


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
