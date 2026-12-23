# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Checks DumpMiner's entry for the MCP Registry, which the .NET tool's package carries, before the package is published.

usage: mcp_server_entry.py <package> --version <version> [--out <file>]

Reads .mcp/server.json from the .nupkg that lists the systems and fails unless:

- the entry and its nuget.org package have the version;
- the package it names is the .nupkg itself, which says that it is a .NET tool and an MCP server;
- the package's README has the line `mcp-name: <the entry's name>`, by which the registry knows that who publishes the
  entry owns the package. nuget.org keeps a version's README for good, so without the line the version could never be
  registered;
- the entry has clients start the package with `dnx --verbosity quiet`: dnx otherwise writes a line of its own to the
  output the server answers on, where only messages may be, when it downloads a package on macOS;
- the title and the description have at most the 100 characters that the registry takes.

With --out, the entry is written to the file, for mcp-publisher.
"""

import argparse
import json
import re
import sys
import xml.etree.ElementTree as ElementTree
import zipfile
from pathlib import Path

ENTRY = ".mcp/server.json"
PACKAGE_TYPES = {"DotnetTool", "McpServer"}
QUIET = {"type": "named", "name": "--verbosity", "value": "quiet"}
MAX_TEXT = 100


class EntryError(Exception):
    pass


def check(entry: dict, package_id: str, package_types: set[str], readme: str, version: str) -> list[str]:
    """What is wrong with the entry, for the package it was read from."""
    problems = []
    name = entry.get("name", "")
    if entry.get("version") != version:
        problems.append(f"the entry's version is {entry.get('version')!r}, not {version}")
    packages = entry.get("packages") or []
    if len(packages) != 1 or packages[0].get("registryType") != "nuget":
        problems.append("the entry does not name exactly one package, on nuget.org")
    else:
        if packages[0].get("identifier") != package_id:
            problems.append(f"the entry names the package {packages[0].get('identifier')!r}, not {package_id}")
        if packages[0].get("version") != version:
            problems.append(f"the entry names version {packages[0].get('version')!r} of the package, not {version}")
        if packages[0].get("runtimeHint") != "dnx" or QUIET not in packages[0].get("runtimeArguments", []):
            problems.append("the entry does not start the package with dnx --verbosity quiet")
    if missing := sorted(PACKAGE_TYPES - package_types):
        problems.append(f"the package does not have the type {', '.join(missing)}")
    # On its own, since the registry refuses a name with another character right after it.
    if not re.search(rf"^<!-- mcp-name: {re.escape(name)} -->$", readme, re.MULTILINE):
        problems.append(f"the package's README has no line <!-- mcp-name: {name} -->")
    for field in ("title", "description"):
        if not 1 <= len(entry.get(field, "")) <= MAX_TEXT:
            problems.append(f"the entry's {field} does not have 1 to {MAX_TEXT} characters")
    return problems


def read(package: Path) -> tuple[bytes, str, set[str], str]:
    """The entry as the package has it, and the package's id, types and README."""
    with zipfile.ZipFile(package) as files:
        names = files.namelist()
        if ENTRY not in names:
            raise EntryError(f"{package.name} has no {ENTRY}")
        nuspecs = [name for name in names if "/" not in name and name.endswith(".nuspec")]
        if len(nuspecs) != 1:
            raise EntryError(f"{package.name} has {len(nuspecs)} .nuspec files")
        nuspec = ElementTree.fromstring(files.read(nuspecs[0]))
        readme = nuspec.findtext(".//{*}metadata/{*}readme")
        if readme is None or readme not in names:
            raise EntryError(f"{package.name} has no README")
        types = {element.get("name", "") for element in nuspec.iterfind(".//{*}packageType")}
        return files.read(ENTRY), nuspec.findtext(".//{*}metadata/{*}id", ""), types, files.read(readme).decode("utf-8-sig")


def main(arguments: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Checks DumpMiner's entry for the MCP Registry in the .NET tool's package.")
    parser.add_argument("package", type=Path)
    parser.add_argument("--version", required=True)
    parser.add_argument("--out", type=Path)
    options = parser.parse_args(arguments)
    try:
        data, package_id, package_types, readme = read(options.package)
        entry = json.loads(data)
        if problems := check(entry, package_id, package_types, readme, options.version):
            raise EntryError("; ".join(problems))
    except (EntryError, OSError, ValueError, zipfile.BadZipFile) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    if options.out is not None:
        options.out.write_bytes(data)
    print(f"{entry['name']} {entry['version']}: the package {package_id} can be registered.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
