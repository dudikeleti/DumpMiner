# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of release_downloads.py: python3 -m unittest discover -s .github/scripts"""

import tempfile
import unittest
from pathlib import Path

from release_downloads import INSTALLERS, DownloadsError, copy, find, section

# The files of the v2.0.0 release.
RELEASE = [
    "DumpMiner-2.0.0-1.x86_64.rpm", "DumpMiner-2.0.0-1.x86_64.rpm.sig", "dumpminer-2.0.0-linux-x64.tar.gz",
    "dumpminer-2.0.0-osx-arm64.tar.gz", "dumpminer-2.0.0-win-x64.zip", "dumpminer.2.0.0.nupkg", "DumpMiner.app.tar.gz",
    "DumpMiner.app.tar.gz.sig", "dumpminer.linux-x64.2.0.0.nupkg", "dumpminer.osx-arm64.2.0.0.nupkg",
    "dumpminer.win-x64.2.0.0.nupkg", "DumpMiner_2.0.0_aarch64.dmg", "DumpMiner_2.0.0_amd64.deb",
    "DumpMiner_2.0.0_amd64.deb.sig", "DumpMiner_2.0.0_x64-setup.exe", "DumpMiner_2.0.0_x64-setup.exe.sig", "latest.json",
    "SHA256SUMS",
]
URL = "https://github.com/dudikeleti/DumpMiner/releases/download/v2.0.0/"


class FindTests(unittest.TestCase):
    def test_each_installer_is_found_without_its_signature(self):
        self.assertEqual(list(find(RELEASE).values()), [
            "DumpMiner_2.0.0_x64-setup.exe", "DumpMiner_2.0.0_aarch64.dmg", "DumpMiner_2.0.0_amd64.deb", "DumpMiner-2.0.0-1.x86_64.rpm",
        ])

    def test_the_copies_match_no_pattern(self):
        self.assertEqual(find(RELEASE + [installer.latest for installer in INSTALLERS]), find(RELEASE))

    def test_a_missing_installer_fails(self):
        with self.assertRaisesRegex(DownloadsError, r"one installer matching \*_aarch64.dmg, found 0"):
            find([file for file in RELEASE if not file.endswith(".dmg")])

    def test_two_installers_of_a_kind_fail(self):
        with self.assertRaisesRegex(DownloadsError, r"\*_amd64.deb, found 2"):
            find(RELEASE + ["DumpMiner_2.0.1_amd64.deb"])


class CopyTests(unittest.TestCase):
    def test_each_installer_gets_a_copy_without_the_version(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            for file in RELEASE:
                (folder / file).write_text(file)
            self.assertEqual(copy(folder), ["DumpMiner-windows-x64-setup.exe", "DumpMiner-macos-arm64.dmg", "DumpMiner-linux-x64.deb", "DumpMiner-linux-x64.rpm"])
            self.assertEqual((folder / "DumpMiner-linux-x64.rpm").read_text(), "DumpMiner-2.0.0-1.x86_64.rpm")
            self.assertEqual((folder / "DumpMiner-windows-x64-setup.exe").read_text(), "DumpMiner_2.0.0_x64-setup.exe")
            self.assertEqual(len(list(folder.iterdir())), len(RELEASE) + 4)

    def test_a_second_copy_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            for file in RELEASE:
                (folder / file).write_text(file)
            copy(folder)
            with self.assertRaisesRegex(DownloadsError, "DumpMiner-windows-x64-setup.exe is already in"):
                copy(folder)


class SectionTests(unittest.TestCase):
    def test_it_links_each_installer_of_the_tag(self):
        text = section(RELEASE, "dudikeleti/DumpMiner", "v2.0.0")
        self.assertTrue(text.startswith("## Download\n"))
        for file in ["DumpMiner_2.0.0_x64-setup.exe", "DumpMiner_2.0.0_aarch64.dmg", "DumpMiner_2.0.0_amd64.deb", "DumpMiner-2.0.0-1.x86_64.rpm"]:
            with self.subTest(file):
                self.assertIn(f"[{file}]({URL}{file})", text)
        self.assertIn("`dotnet tool install --global dumpminer --version 2.0.0`", text)
        self.assertIn("(https://github.com/dudikeleti/DumpMiner/blob/v2.0.0/docs/install.md)", text)
        self.assertIn(f"[`DumpMiner-practice-dump.zip`]({URL}DumpMiner-practice-dump.zip)", text)
        self.assertIn("(https://github.com/dudikeleti/DumpMiner/blob/v2.0.0/docs/practice.md)", text)
        self.assertIn("`DumpMiner-windows-x64-setup.exe`, `DumpMiner-macos-arm64.dmg`, `DumpMiner-linux-x64.deb` and `DumpMiner-linux-x64.rpm`", text)

    def test_a_prerelease_links_its_own_files_under_its_tag(self):
        files = [file.replace("2.0.0-1.x86_64", "2.1.0~rc.1-1.x86_64") for file in RELEASE]
        text = section(files, "dudikeleti/DumpMiner", "v2.1.0-rc.1")
        self.assertIn("[DumpMiner-2.1.0~rc.1-1.x86_64.rpm](https://github.com/dudikeleti/DumpMiner/releases/download/v2.1.0-rc.1/DumpMiner-2.1.0~rc.1-1.x86_64.rpm)", text)
        self.assertIn("--version 2.1.0-rc.1`", text)


if __name__ == "__main__":
    unittest.main()
