# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of release_notes.py: python3 -m unittest discover -s .github/scripts"""

import re
import unittest

from release_notes import NotesError, notes, release_version

CHANGELOG = """# Changelog

All notable changes to DumpMiner are documented in this file.

## [Unreleased]

- Something on master.

## [2.1.0] - Unreleased

### Added

- A rule.

## [2.0.0] - 2026-12-20

### Added

- The command-line tool on nuget.org.

### Fixed

- A crash.

## [1.5.0] - 2020-01-01

- The last WPF release.

[Unreleased]: https://github.com/dudikeleti/DumpMiner/compare/v2.0.0...HEAD
[2.0.0]: https://github.com/dudikeleti/DumpMiner/compare/v1.5.0...v2.0.0
[1.5.0]: https://github.com/dudikeleti/DumpMiner/releases/tag/v1.5.0
"""


class VersionTests(unittest.TestCase):
    def test_a_tag_or_version_gives_the_release_it_leads_to_and_whether_it_is_final(self):
        for given, expected in [
            ("2.0.0", ("2.0.0", True)),
            ("v2.0.0", ("2.0.0", True)),
            ("v2.0.0-rc.3", ("2.0.0", False)),
            ("2.0.0-dev.17", ("2.0.0", False)),
            ("v10.11.12+build", ("10.11.12", True)),
            ("v2.0.0-rc.1+build", ("2.0.0", False)),
        ]:
            with self.subTest(given):
                self.assertEqual(release_version(given), expected)

    def test_anything_else_is_refused(self):
        for given in ["2.0", "release-2.0.0", "v2.0.0.1", ""]:
            with self.subTest(given), self.assertRaises(NotesError):
                release_version(given)


class NotesTests(unittest.TestCase):
    def test_a_released_version_has_its_section_up_to_the_next(self):
        self.assertEqual(notes(CHANGELOG, "2.0.0"), "### Added\n\n- The command-line tool on nuget.org.\n\n### Fixed\n\n- A crash.\n")

    def test_an_unreleased_version_has_its_section(self):
        self.assertEqual(notes(CHANGELOG, "2.1.0"), "### Added\n\n- A rule.\n")

    def test_a_final_release_has_its_dated_section(self):
        self.assertEqual(notes(CHANGELOG, "2.0.0", final=True), "### Added\n\n- The command-line tool on nuget.org.\n\n### Fixed\n\n- A crash.\n")

    def test_a_final_release_of_an_unreleased_section_fails(self):
        with self.assertRaisesRegex(NotesError, r"2.1.0 is headed Unreleased; a final release needs its date"):
            notes(CHANGELOG, "2.1.0", final=True)

    def test_the_last_section_leaves_out_the_version_links(self):
        self.assertEqual(notes(CHANGELOG, "1.5.0"), "- The last WPF release.\n")

    def test_windows_line_ends_are_read(self):
        self.assertEqual(notes(CHANGELOG.replace("\n", "\r\n"), "2.1.0"), "### Added\n\n- A rule.\n")

    def test_a_missing_version_fails(self):
        with self.assertRaisesRegex(NotesError, r"no section headed `## \[3.0.0\] - YYYY-MM-DD`"):
            notes(CHANGELOG, "3.0.0")

    def test_a_heading_in_another_form_is_named(self):
        for heading in ["## 3.0.0 - 2027-01-01", "## [3.0.0] – 2027-01-01", "## [3.0.0] - January 2027", "### [3.0.0] - 2027-01-01"]:
            with self.subTest(heading), self.assertRaisesRegex(NotesError, "in another form: " + re.escape(repr(heading))):
                notes(f"# Changelog\n\n{heading}\n\n- Text.\n", "3.0.0")

    def test_an_empty_section_fails(self):
        with self.assertRaisesRegex(NotesError, "section for 3.0.0 is empty"):
            notes("## [3.0.0] - Unreleased\n\n\n## [2.0.0] - 2026-12-20\n\n- Text.\n", "3.0.0")

    def test_a_version_listed_twice_fails(self):
        with self.assertRaisesRegex(NotesError, "2 sections for 3.0.0"):
            notes("## [3.0.0] - Unreleased\n\n- One.\n\n## [3.0.0] - 2027-01-01\n\n- Two.\n", "3.0.0")


if __name__ == "__main__":
    unittest.main()
