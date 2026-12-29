#!/usr/bin/env python3
"""Publish, inventory and package one Wayfarer Wanderer release target."""
import argparse
import hashlib
import json
import mmap
import os
import platform
import re
import shutil
import subprocess
import sys
import tarfile
import urllib.request
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]

# The Linux desktop entry's id, as src/WayfarerWanderer.App/Shell/Welcome/LinuxRecentlyUsed.cs names it.
DESKTOP_ENTRY = "io.github.kzagoris.WayfarerWanderer"

APPIMAGETOOL_VERSION = "1.9.1"
APPIMAGETOOL_SHA256 = {
    "x86_64": "ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0",
    "aarch64": "f0837e7448a0c1e4e650a93bb3e85802546e60654ef287576f46c71c126a9158",
}
LINUX_ARCH = {
    "linux-x64": "x86_64",
    "linux-arm64": "aarch64",
}


def version():
    """Wayfarer's own version, as Directory.Build.props declares it."""
    found = re.search(r"<Version>([^<]+)</Version>", (ROOT / "Directory.Build.props").read_text(encoding="utf-8"))
    if found is None:
        raise SystemExit("Directory.Build.props declares no <Version>")
    return found.group(1).strip()


def portable_of(output, rid):
    """The portable build beside a package, named as Updates/Releases.cs's ThisSystemsAsset(portable: true) names it:
    Windows' WayfarerWanderer-windows-x64-portable.zip, macOS's WayfarerWanderer-macos-arm64.zip. Linux's archive is
    both."""
    return output.with_name(f"{output.stem}-portable.zip") if rid.startswith("win") else output.with_suffix(".zip")


def appimage_of(output):
    """The Linux AppImage beside the tarball, named as Updates/Releases.cs's ThisSystemsAsset(appImage: true) names it."""
    name = output.name
    base = name[:-len(".tar.gz")] if name.endswith(".tar.gz") else output.stem
    return output.with_name(f"{base}.AppImage")


def command(arguments, *, cwd=ROOT, env=None):
    subprocess.run([str(argument) for argument in arguments], cwd=cwd, env=env, check=True)


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as file:
        for chunk in iter(lambda: file.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def ensure_appimagetool():
    """Returns a local appimagetool executable, downloading and verifying the pinned release when none is installed."""
    explicit = os.environ.get("APPIMAGETOOL")
    if explicit:
        return Path(explicit)
    installed = shutil.which("appimagetool")
    if installed:
        return Path(installed)
    machine = platform.machine().lower()
    host_arch = {"x86_64": "x86_64", "amd64": "x86_64", "aarch64": "aarch64", "arm64": "aarch64"}.get(machine)
    if host_arch not in APPIMAGETOOL_SHA256:
        raise SystemExit(f"Unsupported host architecture for appimagetool: {machine}")
    expected = APPIMAGETOOL_SHA256[host_arch]
    cached = ROOT / "artifacts" / "tools" / f"appimagetool-{APPIMAGETOOL_VERSION}-{host_arch}.AppImage"
    if cached.is_file() and sha256_file(cached) == expected:
        cached.chmod(0o755)
        return cached
    cached.parent.mkdir(parents=True, exist_ok=True)
    url = f"https://github.com/AppImage/appimagetool/releases/download/{APPIMAGETOOL_VERSION}/appimagetool-{host_arch}.AppImage"
    partial = cached.with_suffix(".partial")
    urllib.request.urlretrieve(url, partial)
    actual = sha256_file(partial)
    if actual != expected:
        partial.unlink(missing_ok=True)
        raise SystemExit(f"appimagetool SHA-256 mismatch: expected {expected}, got {actual}")
    partial.chmod(0o755)
    partial.replace(cached)
    return cached


def apply_unix_modes(root):
    """Applies the same 755/644 rules as unix_mode() on disk for an AppDir."""
    for path in root.rglob("*"):
        if path.is_symlink():
            continue
        if path.is_dir():
            path.chmod(0o755)
        elif path.is_file():
            with open(path, "rb") as file:
                start = file.read(4)
            path.chmod(0o755 if start == b"\x7fELF" or start.startswith(b"#!") else 0o644)


def unix_mode(source):
    """Sets each packed file's mode from its content rather than the file system, so a Linux archive made on Windows,
    whose files carry no executable bit, starts the same: executables and scripts 755, everything else 644."""
    def chosen(member):
        member.uid = member.gid = 0
        member.uname = member.gname = ""
        if member.isdir():
            member.mode = 0o755
        elif member.isfile():
            with open(source / member.name, "rb") as file:
                start = file.read(4)
            member.mode = 0o755 if start == b"\x7fELF" or start.startswith(b"#!") else 0o644
        return member
    return chosen


def linux(publish, output):
    staging = output.parent / "linux-package"
    if staging.exists():
        shutil.rmtree(staging)
    (staging / "WayfarerWanderer").mkdir(parents=True)
    shutil.copytree(publish, staging / "WayfarerWanderer", dirs_exist_ok=True)
    installer = staging / "install.sh"
    installer.write_text(
        "#!/usr/bin/env sh\n"
        "set -eu\n"
        'prefix="${1:-"$HOME/.local/share/wayfarer-wanderer"}"\n'
        'mkdir -p "$prefix"\n'
        'cp -R WayfarerWanderer/. "$prefix/"\n'
        'sh "$prefix/refresh-desktop.sh" "$prefix"\n',
        encoding="utf-8",
        newline="\n",
    )
    (staging / "WayfarerWanderer" / "refresh-desktop.sh").write_text(
        "#!/usr/bin/env sh\n"
        "set -eu\n"
        'prefix="$1"\n'
        'mkdir -p "$HOME/.local/bin"\n'
        'ln -sf "$prefix/WayfarerWanderer.App" "$HOME/.local/bin/wayfarer-wanderer"\n'
        # The desktop entry the app finds itself by to list its recent folders as recently used (LinuxRecentlyUsed.cs),
        # its Exec the installed program itself, which KDE matches the list's entries to.
        'applications="${XDG_DATA_HOME:-"$HOME/.local/share"}/applications"\n'
        'mkdir -p "$applications"\n'
        f'cat > "$applications/{DESKTOP_ENTRY}.desktop" <<EOF\n'
        "[Desktop Entry]\n"
        "Type=Application\n"
        "Name=Wayfarer Wanderer\n"
        "Comment=An IDE for Java and Kotlin\n"
        'Exec="$prefix/WayfarerWanderer.App" %f\n'
        "Terminal=false\n"
        "Categories=Development;IDE;\n"
        f"StartupWMClass=WayfarerWanderer.App\n"
        "EOF\n"
        'command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$applications" || true\n',
        encoding="utf-8",
        newline="\n",
    )
    with tarfile.open(output, "w:gz") as archive:
        for item in sorted(staging.iterdir()):
            archive.add(item, arcname=item.name, filter=unix_mode(staging))


def linux_appimage(publish, output, rid):
    """Packs the Linux publish into a self-contained Type-2 AppImage beside the tarball."""
    arch = LINUX_ARCH[rid]
    appimage = appimage_of(output)
    staging_root = output.parent / "linux-appimage"
    if staging_root.exists():
        shutil.rmtree(staging_root)
    appdir = staging_root / "WayfarerWanderer.AppDir"
    bin_dir = appdir / "usr" / "bin"
    bin_dir.mkdir(parents=True)
    shutil.copytree(publish, bin_dir, dirs_exist_ok=True)
    apply_unix_modes(bin_dir)

    apprun = appdir / "AppRun"
    apprun.write_text(
        "#!/usr/bin/env sh\n"
        "set -eu\n"
        'here="${APPDIR:-$(dirname "$(readlink -f "$0")")}"\n'
        'exec "$here/usr/bin/WayfarerWanderer.App" "$@"\n',
        encoding="utf-8",
        newline="\n",
    )
    apprun.chmod(0o755)

    desktop = appdir / f"{DESKTOP_ENTRY}.desktop"
    desktop.write_text(
        "[Desktop Entry]\n"
        "Type=Application\n"
        "Name=Wayfarer Wanderer\n"
        "Comment=An IDE for Java and Kotlin\n"
        "Exec=WayfarerWanderer.App %f\n"
        f"Icon={DESKTOP_ENTRY}\n"
        "Terminal=false\n"
        "Categories=Development;IDE;\n"
        "StartupWMClass=WayfarerWanderer.App\n",
        encoding="utf-8",
        newline="\n",
    )
    desktop.chmod(0o644)

    icon_source = ROOT / "src" / "WayfarerWanderer.App" / "Shell" / "Assets" / "wayfarer.png"
    if not icon_source.is_file():
        raise SystemExit(f"Missing AppImage icon: {icon_source}")
    icon_name = f"{DESKTOP_ENTRY}.png"
    shutil.copy2(icon_source, appdir / icon_name)
    (appdir / icon_name).chmod(0o644)
    hicolor = appdir / "usr" / "share" / "icons" / "hicolor" / "256x256" / "apps"
    hicolor.mkdir(parents=True, exist_ok=True)
    shutil.copy2(icon_source, hicolor / icon_name)
    (hicolor / icon_name).chmod(0o644)
    (appdir / ".DirIcon").symlink_to(icon_name)

    appimage.unlink(missing_ok=True)
    tool = ensure_appimagetool()
    env = os.environ.copy()
    env["ARCH"] = arch
    env["APPIMAGE_EXTRACT_AND_RUN"] = "1"
    command([tool, "--no-appstream", appdir, appimage], env=env)

    with open(appimage, "rb") as file:
        header = file.read(16)
    if len(header) < 11 or header[:4] != b"\x7fELF" or header[8:11] != b"AI\x02":
        raise SystemExit(f"{appimage} does not carry a Type-2 AppImage header")
    appimage.chmod(0o755)
    return appimage


def windows(publish, output, rid):
    command(["dotnet", "tool", "restore"])
    # The title names the shortcuts and the installed app in Windows' search and app list; left out, they take the id.
    # Off Windows, Velopack's [win] directive builds the same Setup and update feed, unsigned as on Windows.
    # vpk targets .NET 10; rolling forward lets it run where only the repository's .NET 11 SDK is installed.
    cross = [] if platform.system() == "Windows" else ["[win]"]
    command(["dotnet", "tool", "run", "--allow-roll-forward", "vpk", *cross, "pack", "--packId", "WayfarerWanderer", "--packTitle", "Wayfarer Wanderer",
             "--packVersion", version(), "--packDir", publish, "--mainExe", "WayfarerWanderer.App.exe",
             "--outputDir", output.parent, "--runtime", rid, "--channel", rid, "--noPortable"])
    setup, = output.parent.glob("*-Setup.exe")
    setup.replace(output)
    # The portable build (ThisCopy.cs): the app's folder as published, nothing of Velopack's, in a WayfarerWanderer folder.
    # A data folder made beside its executable keeps all its state there.
    staging = output.parent / "windows-portable"
    if staging.exists():
        shutil.rmtree(staging)
    shutil.copytree(publish, staging / "WayfarerWanderer")
    # Never taken for an installed copy, whatever the publish folder holds.
    (staging / "WayfarerWanderer" / "sq.version").unlink(missing_ok=True)
    archive = shutil.make_archive(str(portable_of(output, rid).with_suffix("")), "zip", root_dir=staging, base_dir="WayfarerWanderer")
    return Path(archive)


def macos(publish, output):
    hdiutil = shutil.which("hdiutil")
    if hdiutil is None:
        raise SystemExit("hdiutil is required for the macOS DMG")
    staging = output.parent / "mac-package"
    if staging.exists():
        shutil.rmtree(staging)
    bundle = staging / "WayfarerWanderer.app"
    contents = bundle / "Contents"
    macos_dir = contents / "MacOS"
    resources = contents / "Resources"
    macos_dir.mkdir(parents=True, exist_ok=True)
    resources.mkdir(parents=True, exist_ok=True)
    shutil.copytree(publish, resources / "app", dirs_exist_ok=True)
    launcher = macos_dir / "WayfarerWanderer"
    launcher.write_text(
        "#!/bin/sh\n"
        'exec "$(dirname "$0")/../Resources/app/WayfarerWanderer.App" "$@"\n',
        encoding="utf-8",
    )
    launcher.chmod(0o755)
    (contents / "Info.plist").write_text(
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        '<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" '
        '"http://www.apple.com/DTDs/PropertyList-1.0.dtd">\n'
        '<plist version="1.0"><dict><key>CFBundleExecutable</key>'
        '<string>WayfarerWanderer</string><key>CFBundleIdentifier</key>'
        '<string>org.wayfarer.WayfarerWanderer</string><key>CFBundleName</key>'
        f'<string>Wayfarer Wanderer</string><key>CFBundleShortVersionString</key><string>{version()}</string><key>CFBundleVersion</key><string>{version()}</string>'
        # The HTML preview's web view loads its page from this machine's own server, over plain HTTP (PageServer.cs).
        '<key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/></dict></dict></plist>\n',
        encoding="utf-8",
    )
    command(["codesign", "--force", "--deep", "--sign", "-", bundle])
    command([hdiutil, "create", "-volname", "Wayfarer Wanderer", "-srcfolder", staging, "-ov", "-format", "UDZO", output])
    # The portable build (ThisCopy.cs): the signed app in a WayfarerWanderer folder, a data folder made beside the app
    # keeping all its state there.
    portable_staging = output.parent / "mac-portable"
    if portable_staging.exists():
        shutil.rmtree(portable_staging)
    (portable_staging / "WayfarerWanderer").mkdir(parents=True)
    command(["ditto", bundle, portable_staging / "WayfarerWanderer" / bundle.name])
    archive = portable_of(output, "osx")
    archive.unlink(missing_ok=True)
    command(["ditto", "-c", "-k", "--sequesterRsrc", "--keepParent", portable_staging / "WayfarerWanderer", archive])
    return archive


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", required=True, choices=(
        "win-x64", "win-arm64", "osx-arm64", "osx-x64", "linux-x64", "linux-arm64"
    ))
    parser.add_argument("--output", type=Path, required=True)
    arguments = parser.parse_args()

    check = "--manifest-only" if os.environ.get("GITHUB_ACTIONS") == "true" else "--verify"
    command([sys.executable, "tools/release-media.py", check])
    highlights = ROOT / "docs/releases" / version() / "highlights.json"
    prepared = highlights.read_bytes() if highlights.exists() else None
    output = arguments.output.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    publish = ROOT / "artifacts" / "publish" / "WayfarerWanderer.App" / f"release_{arguments.rid}"
    command([
        "dotnet", "restore", "src/WayfarerWanderer.App",
        f"-p:RuntimeIdentifier={arguments.rid}", "-p:SelfContained=true", "-p:Configuration=Release",
        "--locked-mode", "--configfile", "vendor/passenger/nuget.config",
    ])
    command([
        "dotnet", "publish", "src/WayfarerWanderer.App", "-c", "Release", "-r", arguments.rid,
        "--self-contained", "--no-restore",
    ])
    if prepared != (highlights.read_bytes() if highlights.exists() else None):
        raise SystemExit("Highlights changed during publish. Verify the release inputs and rebuild.")
    if prepared is not None:
        with (publish / "WayfarerWanderer.App.dll").open("rb") as dll, mmap.mmap(dll.fileno(), 0, access=mmap.ACCESS_READ) as app:
            if app.find(prepared) < 0:
                raise SystemExit("Published app lacks the prepared highlights manifest. Clean and rebuild.")
            for item in json.loads(prepared)["highlights"]:
                poster = (highlights.parent / item["image"]).read_bytes()
                if hashlib.sha256(poster).hexdigest() != item["imageSha256"] or app.find(poster) < 0:
                    raise SystemExit("Published app lacks the verified poster " + item["image"])
    inventory = output.parent / f"{output.stem}-inventory.json"
    command([sys.executable, "tools/check-publish.py", publish, inventory])
    appimage = None
    if arguments.rid.startswith("linux-"):
        linux(publish, output)
        portable = output
        if platform.system() == "Linux":
            appimage = linux_appimage(publish, output, arguments.rid)
    elif arguments.rid.startswith("win-"):
        portable = windows(publish, output, arguments.rid)
    else:
        portable = macos(publish, output)
    manifest = {"rid": arguments.rid, "package": str(output), "portable": str(portable), "inventory": str(inventory)}
    if appimage is not None:
        manifest["appimage"] = str(appimage)
    (output.parent / f"{output.stem}-package.json").write_text(
        json.dumps(manifest, indent=2) + "\n",
        encoding="utf-8",
    )


if __name__ == "__main__":
    main()
