# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""The desktop app's installers in a release: their copies without the version, and the notes' Download section.

usage: release_downloads.py copy <folder>
       release_downloads.py notes <folder> --repository <owner/name> --tag <tag>

`copy` adds a copy of each installer under a name without the version, so that a link to
https://github.com/<owner/name>/releases/latest/download/<name> always gives the latest release's installer. `notes`
prints the Download section that opens the release notes, with a link to each installer of the tag.

Both fail unless the folder holds exactly one installer of each kind.
"""

import argparse
import shutil
import sys
from dataclasses import dataclass
from fnmatch import fnmatchcase
from pathlib import Path
from urllib.parse import quote


@dataclass(frozen=True)
class Installer:
    pattern: str
    """How the bundler names it, with the version; the same patterns as release.yml's check and latest-json.mjs."""
    latest: str
    """Its copy's name, without the version, which no pattern matches."""


WINDOWS = Installer("*_x64-setup.exe", "DumpMiner-windows-x64-setup.exe")
MACOS = Installer("*_aarch64.dmg", "DumpMiner-macos-arm64.dmg")
DEB = Installer("*_amd64.deb", "DumpMiner-linux-x64.deb")
RPM = Installer("*.x86_64.rpm", "DumpMiner-linux-x64.rpm")
INSTALLERS = [WINDOWS, MACOS, DEB, RPM]

PRACTICE_DUMP = "DumpMiner-practice-dump.zip"


class DownloadsError(Exception):
    pass


def find(files: list[str]) -> dict[Installer, str]:
    """The file of each installer, by its pattern; fails unless each pattern matches exactly one file."""
    found = {}
    for installer in INSTALLERS:
        matches = sorted(file for file in files if fnmatchcase(file, installer.pattern))
        if len(matches) != 1:
            raise DownloadsError(f"expected one installer matching {installer.pattern}, found {len(matches)}: {matches}")
        found[installer] = matches[0]
    return found


def copy(folder: Path) -> list[str]:
    """Copies each installer to its name without the version; fails if that name is taken."""
    found = find([path.name for path in folder.iterdir() if path.is_file()])
    for installer, file in found.items():
        target = folder / installer.latest
        if target.exists():
            raise DownloadsError(f"{target.name} is already in {folder}")
        shutil.copyfile(folder / file, target)
    return [installer.latest for installer in found]


def section(files: list[str], repository: str, tag: str) -> str:
    """The Download section of the tag's release notes."""
    found = find(files)
    version = tag.removeprefix("v")
    releases = f"https://github.com/{repository}/releases"

    def link(installer: Installer) -> str:
        return f"[{found[installer]}]({releases}/download/{quote(tag)}/{quote(found[installer])})"

    latest = ", ".join(f"`{installer.latest}`" for installer in INSTALLERS[:-1]) + f" and `{INSTALLERS[-1].latest}`"
    return f"""## Download

The desktop app:

- **Windows** (x64): {link(WINDOWS)} installs for the current user, without administrator rights. It is not code signed yet, so SmartScreen may ask you to confirm.
- **macOS** (Apple silicon): open {link(MACOS)} and drag DumpMiner to Applications. The app is not notarized: on first open, confirm it in System Settings > Privacy & Security > Open Anyway.
- **Linux** (x64, glibc): {link(DEB)} for Debian and Ubuntu, {link(RPM)} for Fedora.

Each installer is here a second time, the same file under a name without the version: {latest}. A link to `{releases}/latest/download/` and one of these names always gives the latest release's installer.

The command-line tool and MCP server, `dumpminer`, without the app; it brings its own .NET runtime, and on Linux needs glibc (not Alpine):

- **.NET tool**, from nuget.org: `dotnet tool install --global dumpminer --version {version}`, with the .NET 10 SDK or later. The `.nupkg` files here are its packages.
- **Archives**: `dumpminer-{version}-win-x64.zip`, `dumpminer-{version}-linux-x64.tar.gz` and `dumpminer-{version}-osx-arm64.tar.gz` each hold one folder; run `dumpminer` from it. On macOS, if the system refuses to run it, remove the quarantine attribute: `xattr -dr com.apple.quarantine dumpminer-{version}-osx-arm64`.

A crash to practise on: [`{PRACTICE_DUMP}`]({releases}/download/{quote(tag)}/{PRACTICE_DUMP}), a dump with the program it is of, and [the questions to answer](https://github.com/{repository}/blob/{quote(tag)}/docs/practice.md).

Step by step, with what each system asks the first time: [Installing DumpMiner](https://github.com/{repository}/blob/{quote(tag)}/docs/install.md). Check a download with `SHA256SUMS`, or check where it was built with `gh attestation verify <file> --repo {repository}`. Built by this repository's release workflow from {tag}.
"""


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest="command", required=True)
    copy_command = commands.add_parser("copy", help="copy each installer to its name without the version")
    copy_command.add_argument("folder", type=Path)
    notes_command = commands.add_parser("notes", help="print the Download section of the release notes")
    notes_command.add_argument("folder", type=Path)
    notes_command.add_argument("--repository", required=True, help="owner/name, as in GITHUB_REPOSITORY")
    notes_command.add_argument("--tag", required=True, help="the release's tag, such as v2.0.0")
    arguments = parser.parse_args()
    try:
        if arguments.command == "copy":
            for name in copy(arguments.folder):
                print(f"Copied the installer to {name}.")
        else:
            sys.stdout.write(section([path.name for path in arguments.folder.iterdir() if path.is_file()], arguments.repository, arguments.tag))
    except (DownloadsError, OSError) as error:
        print(f"error: {arguments.folder}: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
