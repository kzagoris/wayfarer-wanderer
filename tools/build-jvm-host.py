#!/usr/bin/env python3
"""Builds Wayfarer Wanderer's JVM project host, its FXML and Compose previewers and its GUI form compiler and form
previewer and stages them under artifacts/jvm-host, artifacts/fxml-previewer, artifacts/compose-previewer,
artifacts/form-compiler and artifacts/form-previewer, and JaCoCo's jars for Run with Coverage under artifacts/coverage.

All five are built by the host's checked-in Gradle wrapper (jvm/project-host; the previewers, jvm/fxml-previewer,
jvm/compose-previewer and jvm/form-previewer, the form compiler, jvm/form-compiler, and the wire they share,
jvm/preview-wire, are subprojects of its build), whose distribution
checksum, dependency locks and verification metadata are pinned. Building needs a JDK 21 or later: JAVA_HOME when it
names one, else the java on PATH. A clean clone also needs network access once, for the Gradle distribution and the
dependencies.

    python tools/build-jvm-host.py [--stage DIR] [--previewer-stage DIR] [--compose-previewer-stage DIR]
                                   [--form-compiler-stage DIR] [--form-previewer-stage DIR] [--coverage-stage DIR]
                                   [--test]

--test also runs the previewers' and the form compiler's tests, which draw with JavaFX, Compose and Swing. On Linux JavaFX
needs a display (X11 or Wayland) even offscreen: without one its drawing tests are skipped, so run them under xvfb-run.
Compose, the form compiler and the form previewer need none.
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
HOST = ROOT / "jvm" / "project-host"
MINIMUM_JAVA = 21


def java_home() -> Path:
    """The JDK to build with: JAVA_HOME, else the one whose java is on PATH."""
    candidates: list[Path] = []
    if os.environ.get("JAVA_HOME"):
        candidates.append(Path(os.environ["JAVA_HOME"]))
    on_path = shutil.which("java")
    if on_path:
        home = Path(on_path).resolve().parent.parent
        # A version manager's shim (mise, asdf, scoop) stands in no JDK: the Java it starts says where its home is.
        candidates.append(home if release_feature(home) is not None else said_home(on_path) or home)
    for home in candidates:
        feature = release_feature(home)
        if feature is not None and feature >= MINIMUM_JAVA and has_javac(home):
            return home
    named = ", ".join(f"{home} (Java {release_feature(home) or '?'})" for home in candidates) or "none"
    sys.exit(f"build-jvm-host: the JVM project host needs a JDK {MINIMUM_JAVA} or later to build; found {named}. "
             "Set JAVA_HOME to one, or build with -p:WayfarerSkipJvmHost=true.")


def said_home(java: str) -> Path | None:
    try:
        said = subprocess.run([java, "-XshowSettings:properties", "-version"], capture_output=True, text=True, errors="replace", timeout=30)
    except (OSError, subprocess.TimeoutExpired):
        return None
    match = re.search(r"^\s*java\.home = (.+?)\s*$", said.stderr + "\n" + said.stdout, re.MULTILINE)
    return Path(match.group(1)) if match else None


def release_feature(home: Path) -> int | None:
    try:
        text = (home / "release").read_text(encoding="utf-8", errors="replace")
    except OSError:
        return None
    match = re.search(r'^JAVA_VERSION="(?:1\.)?(\d+)', text, re.MULTILINE)
    return int(match.group(1)) if match else None


def has_javac(home: Path) -> bool:
    return (home / "bin" / ("javac.exe" if os.name == "nt" else "javac")).exists()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--stage", type=Path, default=ROOT / "artifacts" / "jvm-host", help="folder to stage into")
    parser.add_argument("--previewer-stage", type=Path, default=ROOT / "artifacts" / "fxml-previewer",
                        help="folder to stage the FXML previewer into")
    parser.add_argument("--compose-previewer-stage", type=Path, default=ROOT / "artifacts" / "compose-previewer",
                        help="folder to stage the Compose previewer into")
    parser.add_argument("--form-compiler-stage", type=Path, default=ROOT / "artifacts" / "form-compiler",
                        help="folder to stage the GUI form compiler into")
    parser.add_argument("--form-previewer-stage", type=Path, default=ROOT / "artifacts" / "form-previewer",
                        help="folder to stage the GUI form previewer into")
    parser.add_argument("--coverage-stage", type=Path, default=ROOT / "artifacts" / "coverage",
                        help="folder to stage JaCoCo's agent and report tool into")
    parser.add_argument("--test", action="store_true", help="also run the host's and the previewer's own tests")
    args = parser.parse_args()

    home = java_home()
    wrapper = HOST / ("gradlew.bat" if os.name == "nt" else "gradlew")
    tasks = ["stage", "stagePreviewer", "stageComposePreviewer", "stageFormCompiler", "stageFormPreviewer", "stageCoverage"] + (["test"] if args.test else [])
    command = [str(wrapper), "--no-daemon", "--quiet", "--console=plain", *tasks, f"-PstageDir={args.stage.resolve()}",
               f"-PpreviewerStageDir={args.previewer_stage.resolve()}",
               f"-PcomposePreviewerStageDir={args.compose_previewer_stage.resolve()}",
               f"-PformCompilerStageDir={args.form_compiler_stage.resolve()}",
               f"-PformPreviewerStageDir={args.form_previewer_stage.resolve()}",
               f"-PcoverageStageDir={args.coverage_stage.resolve()}"]
    environment = dict(os.environ, JAVA_HOME=str(home))
    print(f"build-jvm-host: building with {home} into {args.stage.resolve()}, {args.previewer_stage.resolve()}, "
          f"{args.compose_previewer_stage.resolve()}, {args.form_compiler_stage.resolve()}, "
          f"{args.form_previewer_stage.resolve()} and {args.coverage_stage.resolve()}", flush=True)
    completed = subprocess.run(command, cwd=HOST, env=environment)
    if completed.returncode != 0:
        print("build-jvm-host: the host's Gradle build failed (a clean clone needs network access once for the "
              "Gradle distribution and the host's dependencies)", file=sys.stderr)
        return completed.returncode
    if not (args.stage / "host.jar").exists():
        print(f"build-jvm-host: the build left no host.jar in {args.stage}", file=sys.stderr)
        return 1
    if not (args.previewer_stage / "fxml-previewer.jar").exists():
        print(f"build-jvm-host: the build left no fxml-previewer.jar in {args.previewer_stage}", file=sys.stderr)
        return 1
    if not (args.compose_previewer_stage / "compose-previewer.jar").exists():
        print(f"build-jvm-host: the build left no compose-previewer.jar in {args.compose_previewer_stage}", file=sys.stderr)
        return 1
    if not (args.form_compiler_stage / "form-compiler.jar").exists():
        print(f"build-jvm-host: the build left no form-compiler.jar in {args.form_compiler_stage}", file=sys.stderr)
        return 1
    if not (args.form_previewer_stage / "form-previewer.jar").exists():
        print(f"build-jvm-host: the build left no form-previewer.jar in {args.form_previewer_stage}", file=sys.stderr)
        return 1
    for jar in ("jacoco-agent.jar", "coverage.jar"):
        if not (args.coverage_stage / jar).exists():
            print(f"build-jvm-host: the build left no {jar} in {args.coverage_stage}", file=sys.stderr)
            return 1
    # Each previewer's manifest names the wire it speaks in lib/ beside it; without it the previewer cannot start.
    for stage in (args.previewer_stage, args.compose_previewer_stage, args.form_previewer_stage):
        if not (stage / "lib" / "preview-wire.jar").exists():
            print(f"build-jvm-host: the build left no lib/preview-wire.jar in {stage}", file=sys.stderr)
            return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
