# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Prints the notes of a version from CHANGELOG.md, for its release.

usage: release_notes.py <version> [--changelog <file>]

The version is X.Y.Z, or a tag such as v2.0.0-rc.3: a prerelease has the notes of the version it leads to. Each
version's section of the changelog is headed exactly `## [X.Y.Z] - YYYY-MM-DD`, or `## [X.Y.Z] - Unreleased` until its
release date is known, and holds everything up to the next heading of that level. A final release, a version without a
prerelease part such as v2.0.0, needs the date. The links of version labels that
Keep a Changelog lists at the end of the file, such as `[2.0.0]: https://...`, are left out.

Fails when the changelog has no section for the version, or more than one, or only an empty one, or when a final
release's section has no date.
"""

import argparse
import re
import sys

VERSION = re.compile(r"^v?(\d+\.\d+\.\d+)(-[^+]*)?(?:\+.*)?$")
HEADING = re.compile(r"^## \[(\d+\.\d+\.\d+)\] - (\d{4}-\d{2}-\d{2}|Unreleased)$")
VERSION_LINK = re.compile(r"^\[(Unreleased|v?\d+\.\d+\.\d+[^\]]*)\]:\s*\S+\s*$", re.IGNORECASE)


class NotesError(Exception):
    pass


def release_version(version: str) -> tuple[str, bool]:
    """X.Y.Z of a version or tag, without its v, prerelease and build, and whether it is a final release."""
    match = VERSION.match(version.strip())
    if not match:
        raise NotesError(f"{version!r} is not a version such as 2.0.0 or a tag such as v2.0.0-rc.1")
    return match.group(1), match.group(2) is None


def notes(changelog: str, version: str, final: bool = False) -> str:
    """The body of the version's section, without its heading and the blank lines around it; a final release's section
    must have its date."""
    lines = changelog.replace("\r\n", "\n").split("\n")
    starts = [index for index, line in enumerate(lines) if (match := HEADING.match(line.rstrip())) and match.group(1) == version]
    if len(starts) > 1:
        raise NotesError(f"the changelog has {len(starts)} sections for {version}")
    if not starts:
        loose = [line for line in lines if line.startswith("#") and re.search(rf"\b{re.escape(version)}\b", line)]
        hint = f"; this heading names it in another form: {loose[0]!r}" if loose else ""
        raise NotesError(f"the changelog has no section headed `## [{version}] - YYYY-MM-DD` or `## [{version}] - Unreleased`{hint}")
    if final and lines[starts[0]].rstrip().endswith("Unreleased"):
        raise NotesError(f"the changelog's section for {version} is headed Unreleased; a final release needs its date, as `## [{version}] - YYYY-MM-DD`")

    body = []
    for line in lines[starts[0] + 1:]:
        if line.startswith(("# ", "## ")):
            break
        if not VERSION_LINK.match(line):
            body.append(line.rstrip())
    text = "\n".join(body).strip("\n")
    if not text.strip():
        raise NotesError(f"the changelog's section for {version} is empty")
    return text + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("version", help="X.Y.Z, or a tag such as v2.0.0-rc.1")
    parser.add_argument("--changelog", default="CHANGELOG.md", help="the changelog file (default: CHANGELOG.md)")
    arguments = parser.parse_args()
    try:
        with open(arguments.changelog, encoding="utf-8-sig") as file:
            text = notes(file.read(), *release_version(arguments.version))
    except (NotesError, OSError) as error:
        print(f"error: {arguments.changelog}: {error}", file=sys.stderr)
        return 1
    sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
