# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of mcp_server_entry.py: python3 -m unittest discover -s .github/scripts"""

import contextlib
import io
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

from mcp_server_entry import ENTRY, QUIET, check, main

ROOT = Path(__file__).resolve().parents[2]
CLI = ROOT / "src" / "DumpMiner.Cli"
NAME = "io.github.dudikeleti/dumpminer"
TYPES = {"DotnetTool", "McpServer"}
README = f"# dumpminer\n\n<!-- mcp-name: {NAME} -->\n\n## Install\n"
NUSPEC = """<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2011/10/nuspec.xsd">
  <metadata>
    <id>dumpminer</id>
    <readme>PACKAGE.md</readme>
    <packageTypes>
      <packageType name="DotnetTool" />
      <packageType name="McpServer" />
    </packageTypes>
  </metadata>
</package>"""


def entry(version: str = "2.2.0", runtime: list[dict] = [QUIET], **changes) -> dict:
    package = {"registryType": "nuget", "identifier": "dumpminer", "version": version, "runtimeHint": "dnx", "runtimeArguments": runtime}
    return {"name": NAME, "title": "DumpMiner", "description": "Explains dumps", "version": version, "packages": [package], **changes}


def problems(document: dict, package_id: str = "dumpminer", types: set[str] = TYPES, readme: str = README) -> list[str]:
    return check(document, package_id, types, readme, "2.2.0")


class CheckTests(unittest.TestCase):
    def test_a_good_entry_passes(self):
        self.assertEqual(problems(entry()), [])

    def test_another_version_fails_for_the_entry_and_its_package(self):
        self.assertEqual(len(problems(entry("$version$"))), 2)

    def test_another_package_fails(self):
        self.assertRegex(problems(entry(), package_id="other")[0], "names the package 'dumpminer', not other")
        self.assertRegex(problems(entry(packages=[]))[0], "exactly one package")

    def test_a_package_that_is_not_an_mcp_server_fails(self):
        self.assertEqual(problems(entry(), types={"DotnetTool"}), ["the package does not have the type McpServer"])

    def test_a_readme_without_the_name_on_a_line_of_its_own_fails(self):
        for readme in ("# dumpminer\n", README.replace("dumpminer -->", "DumpMiner -->"), README.replace("dumpminer -->", "dumpminer-->")):
            self.assertRegex(problems(entry(), readme=readme)[0], "README has no line")

    def test_an_entry_that_lets_dnx_write_to_the_servers_output_fails(self):
        self.assertEqual(problems(entry(runtime=[])), ["the entry does not start the package with dnx --verbosity quiet"])

    def test_a_long_description_fails(self):
        self.assertEqual(problems(entry(description="x" * 100)), [])
        self.assertRegex(problems(entry(description="x" * 101))[0], "description does not have 1 to 100")


class SourceTests(unittest.TestCase):
    """The files in the source tree, before a package is made of them."""

    def test_the_entry_and_the_readme_belong_together(self):
        source = (CLI / ".mcp" / "server.json").read_text(encoding="utf-8")
        document = json.loads(source.replace("$version$", "2.2.0"))
        self.assertEqual(problems(document, readme=(CLI / "PACKAGE.md").read_text(encoding="utf-8")), [])


class PackageTests(unittest.TestCase):
    def run_on(self, files: dict[str, str], out: bool = False) -> tuple[int, str, bytes | None]:
        with tempfile.TemporaryDirectory() as folder:
            package, target = Path(folder, "dumpminer.2.2.0.nupkg"), Path(folder, "server.json")
            with zipfile.ZipFile(package, "w") as archive:
                for name, text in files.items():
                    archive.writestr(name, text)
            output = io.StringIO()
            with contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
                code = main([str(package), "--version", "2.2.0", *(["--out", str(target)] if out else [])])
            return code, output.getvalue(), target.read_bytes() if target.exists() else None

    def test_the_entry_of_a_good_package_is_written_as_it_is(self):
        text = json.dumps(entry(), indent=2)
        code, output, written = self.run_on({"dumpminer.nuspec": NUSPEC, "PACKAGE.md": README, ENTRY: text}, out=True)
        self.assertEqual((code, written), (0, text.encode()), output)

    def test_a_bad_package_writes_nothing(self):
        code, output, written = self.run_on({"dumpminer.nuspec": NUSPEC, "PACKAGE.md": "# dumpminer", ENTRY: json.dumps(entry())}, out=True)
        self.assertEqual((code, written), (1, None))
        self.assertIn("README has no line", output)

    def test_a_package_without_an_entry_fails(self):
        code, output, _ = self.run_on({"dumpminer.nuspec": NUSPEC, "PACKAGE.md": README})
        self.assertEqual(code, 1)
        self.assertIn("has no .mcp/server.json", output)


if __name__ == "__main__":
    unittest.main()
