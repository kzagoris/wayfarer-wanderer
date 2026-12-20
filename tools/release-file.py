#!/usr/bin/env python3
"""Write WayfarerWanderer-release.json among a release's files.

Wayfarer Wanderer reads this manifest first when checking for updates through
GitHub's releases/latest/download/ link, which does not count against GitHub's
API rate limit. The manifest records the format version, the release tag, each
file in the assets directory by name and byte size (excluding the manifest
itself), and the newest security release up to this version with its notes from
docs/releases/X.Y.Z.md (marked with "<!-- Security release -->"). Any symbolic
link or Windows junction in either directory is refused.

Usage:
    python3 -I tools/release-file.py VERSION ASSETS [NOTES]
"""
import json
import os
import re
import sys

# Piped on Windows, stdout/stderr default to the ANSI code page unless reconfigured.
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.stderr.reconfigure(encoding="utf-8", errors="backslashreplace")

TOOL = "release-file.py"
NAME = "WayfarerWanderer-release.json"
# Format version read by Releases.OwnFormat.
FORMAT = 1
NOTES = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "docs", "releases")
# Release version in numeric major.minor.patch form, matching the release workflow.
VERSION = re.compile(r"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$")
# Comment line marking a security release in docs/releases/X.Y.Z.md (ReleaseNotes.SecurityMarker).
MARKER = re.compile(r"^[ \t]*<!-- Security release -->[ \t]*$", re.M)


def linked(path):
    """Whether path is a symbolic link or Windows junction."""
    return os.path.islink(path) or getattr(os.path, "isjunction", lambda _: False)(path)


def refuse(link, folder):
    """Exit when a symbolic link or junction is found in a given directory."""
    sys.exit(
        f"{TOOL}: {link} is a symbolic link, which {TOOL} does not follow: "
        f"it reads and writes only the files of {folder}"
    )


def place(folder, name):
    """Return the path of name directly inside folder, refusing links or separators."""
    if name in ("", os.curdir, os.pardir) or "/" in name or os.sep in name:
        raise ValueError(f"{name!r} is not a valid file name in {folder}")
    path = os.path.join(folder, name)
    if linked(path):
        refuse(path, folder)
    return path


def top_files(folder):
    """Yield every regular file directly inside folder in sorted order; refuse any link."""
    for name in sorted(os.listdir(folder)):
        path = os.path.join(folder, name)
        if linked(path):
            refuse(path, folder)
        if os.path.isfile(path):
            yield path


def order(version):
    """Numeric sort key for a major.minor.patch version string."""
    return tuple(int(part) for part in version.split("."))


def carried(assets):
    """Each file the release carries, by name and size, sorted by name; the manifest itself omitted."""
    return [
        {"name": os.path.basename(path), "size": os.path.getsize(path)}
        for path in top_files(assets)
        if os.path.basename(path) != NAME
    ]


def security(notes, version):
    """Newest security release up to version from docs/releases: its tag and full notes, or None."""
    marked = []
    for path in top_files(notes):
        stem, extension = os.path.splitext(os.path.basename(path))
        if extension == ".md" and VERSION.match(stem) and order(stem) <= order(version):
            with open(path, encoding="utf-8-sig") as file:
                text = file.read()
            if MARKER.search(text):
                marked.append((order(stem), stem, text))
    if not marked:
        return None
    _, newest, text = max(marked)
    return {"tag": f"v{newest}", "notes": text}


def main():
    arguments = sys.argv[1:]
    if len(arguments) not in (2, 3):
        sys.exit("usage: release-file.py VERSION ASSETS [NOTES]")
    version, assets = arguments[0], arguments[1]
    notes = arguments[2] if len(arguments) == 3 else NOTES
    if not VERSION.match(version):
        sys.exit(f"{TOOL}: {version!r} is not a release version in numbers (1.2.3)")
    for folder in (assets, notes):
        if not os.path.isdir(folder) or linked(folder):
            sys.exit(f"{TOOL}: {folder} is not a directory")
    record = {
        "format": FORMAT,
        "tag": f"v{version}",
        "files": carried(assets),
        "security": security(notes, version),
    }
    path = place(assets, NAME)
    with open(path, "w", encoding="utf-8", newline="\n") as file:
        json.dump(record, file, ensure_ascii=False, indent=2)
        file.write("\n")
    newest = record["security"]["tag"] if record["security"] else "none"
    print(f"{TOOL}: wrote {path}: v{version}, {len(record['files'])} files, newest security release {newest}")


if __name__ == "__main__":
    main()
