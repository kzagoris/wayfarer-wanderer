"""Measure opening a workspace: import, warm reopen, first navigation, build evaluations and memory.

    python tools/measure-workspace.py gradle|maven|<jadx clone> [--trials 3] [--build | --import-only] [--out artifacts/workspace-model/<name>]

Build the solution first (Debug). Each trial copies the fixture, or clones the clone, into a new temporary folder
and removes it after, so neither is written to. Every trial starts with no IDE state and a Gradle daemon of its own; downloaded
dependencies are shared. Run nothing else meanwhile. Raw reports, logs and the effective contexts of each trial go to --out,
which a later run into the same folder overwrites; the contexts of all trials must be the same, and a warm opening's those of the cold.
With --import-only they hold the Java server's projects too. See docs/validation/jvm-backends.md.
"""
import argparse
import json
import os
import platform
import shutil
import signal
import stat
import statistics
import subprocess
import sys
import tempfile
import threading
import time
from contextlib import contextmanager
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TESTS = ROOT / "artifacts/bin/WayfarerWanderer.Tests/debug" / ("WayfarerWanderer.Tests.exe" if os.name == "nt" else "WayfarerWanderer.Tests")
LEFT_OUT = shutil.ignore_patterns("build", "target", ".gradle", ".kotlin", "out")
LIMIT = 45 * 60
GIT_LIMIT = 10 * 60
MOST_FROM_GIT = 64 * 1024

# What to go to the declaration of in each language, the first time a file says it past its imports, and the file that declares it.
PLACES = {
    "gradle": [
        dict(language="java", file="service/src/main/java/example/Service.java", find="Greeting", declaration="library/src/main/java/example/Greeting.java"),
        dict(language="kotlin", file="app/src/main/kotlin/example/Main.kt", find="Greeting", declaration="library/src/main/java/example/Greeting.java"),
    ],
    # Java that uses another module's here uses its Kotlin, which the server has only of a build.
    "maven": [
        dict(language="java", file="library/src/main/java/example/shapes/Polygon.java", find="Shape", declaration="library/src/main/java/example/shapes/Shape.java"),
        dict(language="kotlin", file="library/src/main/kotlin/example/Greeting.kt", find="Prefix", declaration="library/src/main/java/example/Prefix.java"),
    ],
    "jadx": [
        dict(language="java", file="jadx-cli/src/main/java/jadx/cli/clst/ConvertToClsSet.java", find="JadxArgs", declaration="jadx-core/src/main/java/jadx/api/JadxArgs.java"),
    ],
}


def end(process):
    """Ends a process this script started and every one it started in turn."""
    if os.name == "nt":
        subprocess.run(["taskkill", "/T", "/F", "/PID", str(process.pid)], capture_output=True)
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    process.wait()


@contextmanager
def started(*command, **options):
    """A process in a group of its own, ended with its children if it is left before it is done: a timeout, an error or Ctrl+C."""
    process = subprocess.Popen(command, start_new_session=os.name != "nt", **options)
    try:
        yield process
    except BaseException:
        end(process)
        raise
    finally:
        if process.stdout:
            process.stdout.close()


def git(*arguments, cwd=None):
    """What a git command prints, which is a line or nothing. Its errors go to the terminal."""
    with started("git", *arguments, cwd=cwd, stdout=subprocess.PIPE) as process:
        watch = threading.Timer(GIT_LIMIT, end, [process])
        watch.start()
        try:
            data = process.stdout.read(MOST_FROM_GIT + 1)
            if len(data) > MOST_FROM_GIT:
                raise SystemExit(f"git {arguments[0]} printed more than {MOST_FROM_GIT} bytes")
            if process.wait():
                raise SystemExit(f"git {arguments[0]} failed or took more than {GIT_LIMIT} s")
        finally:
            watch.cancel()
        return data.decode("utf-8").strip()


def processor():
    """The processor's name and where it was read."""
    if sys.platform == "win32":
        import winreg
        key = r"HARDWARE\DESCRIPTION\System\CentralProcessor\0"
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as opened:
            return winreg.QueryValueEx(opened, "ProcessorNameString")[0].strip(), f"registry HKLM\\{key} ProcessorNameString"
    if sys.platform == "linux":
        with open("/proc/cpuinfo", encoding="utf-8") as file:
            for line in file:
                if line.startswith("model name"):
                    return line.split(":", 1)[1].strip(), "/proc/cpuinfo model name"
    return platform.processor() or platform.machine(), "Python platform"


def remove(folder):
    """Git writes its objects read-only, which Windows does not delete; a daemon may hold a file until it ends."""
    def writable(call, path, _):
        os.chmod(path, stat.S_IWRITE)
        call(path)
    for _ in range(60):
        try:
            shutil.rmtree(folder, onexc=writable)
            return
        except FileNotFoundError:
            return
        except OSError as error:
            held = error
            time.sleep(2)
    print(f"Left behind: {folder} ({held})", file=sys.stderr)


def prepare(source, folder, log, trial):
    if (source / ".git").exists():
        # Its own objects: a hard link's attributes, which remove() changes, would be the source's too.
        git("-c", "advice.detachedHead=false", "clone", "--no-hardlinks", "--quiet", str(source), str(folder))
    else:
        shutil.copytree(source, folder, ignore=LEFT_OUT)
    settings = next((folder / name for name in ("settings.gradle.kts", "settings.gradle") if (folder / name).exists()), None)
    if settings is None:
        return False
    # Maven has no such place: nothing is run on each reading of a POM.
    path = log.as_posix()
    count = f'java.io.File("{path}").appendText("evaluated\\n")' if settings.suffix == ".kts" else f"new File('{path}') << 'evaluated\\n'"
    with settings.open("a", encoding="utf-8", newline="\n") as file:
        file.write(f"\n{count}\n")
    # A daemon is shared by builds whose JVM arguments are the same: one of the trial's own is started for it, and ends soon.
    properties = folder / "gradle.properties"
    lines = properties.read_text(encoding="utf-8") if properties.exists() else ""
    own = f"-Dwayfarer.trial={os.getpid()}.{trial}"
    if "org.gradle.jvmargs=" in lines:
        lines = lines.replace("org.gradle.jvmargs=", f"org.gradle.jvmargs={own} ", 1)
    else:
        lines += f"\norg.gradle.jvmargs={own}\n"
    properties.write_text(lines + "\norg.gradle.daemon.idletimeout=15000\n", encoding="utf-8", newline="\n")
    return True


def located(place, folder):
    for number, text in enumerate((folder / place["file"]).read_text(encoding="utf-8").splitlines()):
        if place["find"] in text and not text.startswith(("import", "package")):
            return dict(language=place["language"], file=place["file"], line=number, column=text.index(place["find"]) + 1, declaration=place["declaration"])
    raise SystemExit(f"{place['find']} is not in {place['file']}")


def measure(name, source, out, trial, build, places):
    work = Path(tempfile.mkdtemp(prefix="wayfarer-measure-")).resolve()
    try:
        folder, log = work / name, work / "evaluations.log"
        counted = prepare(source, folder, log, trial)
        report = out / f"trial-{trial}.json"
        report.unlink(missing_ok=True)
        asked = work / "trial.json"
        (work / "state").mkdir()
        asked.write_text(json.dumps(dict(folder=str(folder), state=str(work / "state"), report=str(report), contexts=str(out / f"contexts-{trial}.txt"),
                                         evaluations=str(log) if counted else None, build=build, places=[located(p, folder) for p in places])), encoding="utf-8")
        # The test takes only a copy in this very folder of the temporary folder for one it may trust.
        temporary = tempfile.gettempdir()
        with (out / f"trial-{trial}.log").open("w", encoding="utf-8") as log_file, started(
                str(TESTS), "-method", "*JvmMeasurementTests.AWorkspaceIsOpenedColdAndWarm", "-noColor", stdout=log_file, stderr=subprocess.STDOUT,
                env=dict(os.environ, WAYFARER_MEASURE_TRIAL=str(asked), TMP=temporary, TEMP=temporary, TMPDIR=temporary)) as test:
            test.wait(LIMIT)
        if test.returncode or not report.exists():
            raise SystemExit(f"Trial {trial} of {name} failed. See {out / f'trial-{trial}.log'}")
        return json.loads(report.read_text(encoding="utf-8"))
    finally:
        remove(work)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("workspace", help="gradle, maven or the folder of a jadx clone; with --import-only, the folder of any clone")
    parser.add_argument("--trials", type=int, default=3)
    parts = parser.add_mutually_exclusive_group()
    parts.add_argument("--build", action="store_true", help="build in the last trial and compare the Java server's errors before and after")
    parts.add_argument("--import-only", action="store_true", help="start no language server")
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    fixture = args.workspace in ("gradle", "maven")
    source = ROOT / "tests/fixtures/jvm" / args.workspace if fixture else Path(args.workspace).resolve()
    name = source.name
    if not source.is_dir() or name not in PLACES and not args.import_only:
        parser.error(f"No place to go to is known for {source}")
    if not TESTS.exists():
        parser.error(f"Build the solution first: {TESTS} is not there")
    out = (args.out or ROOT / "artifacts/workspace-model" / name).resolve()
    if out.is_relative_to(source.resolve()):
        parser.error(f"--out {out} is in {source}, which is not written to")
    out.mkdir(parents=True, exist_ok=True)
    revision = git("log", "-1", "--format=%H", "--", str(source), cwd=ROOT) if fixture else git("rev-parse", "HEAD", cwd=source)

    trials = [measure(name, source, out, n, args.build and n == args.trials, [] if args.import_only else PLACES[name]) for n in range(1, args.trials + 1)]
    wayfarer = git("rev-parse", "HEAD", cwd=ROOT)
    cpu, cpu_source = processor()
    kotlin = trials[0].get("kotlinLsp")
    (out / "run.json").write_text(json.dumps(dict(command=sys.argv, workspace=str(source), revision=revision, wayfarer=wayfarer, system=platform.platform(), threads=os.cpu_count(),
                                                  processor=cpu, processorSource=cpu_source, kotlinLsp=kotlin, kotlinLspSource=trials[0].get("kotlinLspSource")), indent=2), encoding="utf-8")
    contexts = {(out / f"contexts-{n}.txt").read_bytes() for n in range(1, args.trials + 1)}
    print(f"{name} {revision}\n{platform.platform()}, {cpu}, {os.cpu_count()} threads, {trials[0]['jdtls']}, kotlin-lsp {kotlin}, tooling Java {trials[0]['toolingJava']}, "
          f"{trials[0]['modules']} modules, wayfarer {wayfarer}")
    print("| Measure | Median | Range |\n| --- | --- | --- |")
    for key, value in trials[0].items():
        if isinstance(value, int) and key not in ("toolingJava", "modules", "buildExit"):
            values = [t[key] for t in trials]
            print(f"| {key} | {statistics.median(values):g} | {min(values)}–{max(values)} |")
    for n, t in enumerate(trials, 1):
        said = [f"module problems {t['moduleProblems']}"] if t["moduleProblems"] else []
        for key, when in (("errorsBeforeBridge", "at first"), ("errorsAfterBridge", "with the other languages' classes"), ("errorsAfterBuild", "after a build")):
            if key in t:
                said.append(f"{len(t[key]['errors'])} Java errors {when}" + ("" if t[key]["settled"] else " (incomplete: the server was still at work)"))
        if "buildExit" in t:
            said.append(f"build exit {t['buildExit']}")
        if said:
            print(f"Trial {n}: " + ", ".join(said))
    if len(contexts) != 1:
        raise SystemExit(f"The effective contexts differ between trials. Compare {out}/contexts-*.txt")
    print("Effective contexts: the same in every trial")


if __name__ == "__main__":
    main()
