# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of crash_reports.py: python3 -m unittest discover -s .github/scripts"""

import contextlib
import io
import json
import os
import tempfile
import time
import unittest
from pathlib import Path

from crash_reports import FRAMES, describe, main

CRASH = {
    "procName": "pwsh",
    "captureTime": "2026-12-25 21:00:35.0000 +0000",
    "exception": {"type": "EXC_BAD_ACCESS", "signal": "SIGBUS", "subtype": "KERN_MEMORY_ERROR at 0x0000000104a3c000"},
    "termination": {"namespace": "SIGNAL", "code": 10, "indicator": "Bus error: 10"},
    "vmRegionInfo": "0x104a3c000 is in 0x104a00000-0x104b00000;\n      mapped file  104a00000-104b00000",
    "usedImages": [{"name": "libcoreclr.dylib"}, {"name": "libsystem_platform.dylib"}],
    "threads": [
        {"id": 1, "frames": [{"imageIndex": 1, "imageOffset": 4096, "symbol": "idle"}]},
        {
            "id": 2,
            "triggered": True,
            "frames": [{"imageIndex": 1, "imageOffset": 32, "symbol": "_platform_memmove", "symbolLocation": 144}, {"imageIndex": 0, "imageOffset": 4660}],
        },
    ],
}


def report(crash: dict) -> str:
    return json.dumps({"app_name": "pwsh", "bug_type": "309"}) + "\n" + json.dumps(crash, indent=2)


class DescribeTests(unittest.TestCase):
    def test_a_report_says_what_crashed_why_and_where(self):
        self.assertEqual(
            describe(report(CRASH)),
            [
                "pwsh (2026-12-25 21:00:35.0000 +0000)",
                f"  exception: {json.dumps(CRASH['exception'])}",
                f"  termination: {json.dumps(CRASH['termination'])}",
                "  0x104a3c000 is in 0x104a00000-0x104b00000;",
                "        mapped file  104a00000-104b00000",
                "    libsystem_platform.dylib _platform_memmove+144",
                "    libcoreclr.dylib +0x1234",
            ],
        )

    def test_a_report_without_the_optional_parts_still_names_the_program(self):
        self.assertEqual(describe(report({})), ["pwsh (time unknown)"])

    def test_a_frame_in_no_image_and_a_deep_stack_are_no_trouble(self):
        frames = [{"imageOffset": 1}] * (FRAMES + 5)
        self.assertEqual(describe(report({"threads": [{"triggered": True, "frames": frames}]}))[1:], ["    ? +0x1"] * FRAMES)


class MainTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)

    def write(self, name: str, text: str, minutes_ago: float) -> None:
        path = self.folder / name
        path.write_text(text, encoding="utf-8")
        written = time.time() - minutes_ago * 60
        os.utime(path, (written, written))

    def printed(self, *arguments: str) -> str:
        with contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertEqual(main([*arguments, str(self.folder)]), 0)
        return output.getvalue()

    def test_only_the_newest_reports_of_the_last_minutes_are_printed_newest_first(self):
        for name, minutes_ago in (("old", 20), ("third", 3), ("first", 1), ("second", 2)):
            self.write(f"{name}.ips", report({"procName": name}), minutes_ago)
        self.write("first.txt", "not a crash report", 0)
        self.assertEqual([line.split()[0] for line in self.printed("--top", "2").splitlines()], ["first", "second"])
        self.assertEqual([line.split()[0] for line in self.printed().splitlines()], ["first", "second", "third"])

    def test_a_damaged_report_does_not_hide_the_others(self):
        self.write("cut.ips", report(CRASH)[:200], 0)
        self.write("whole.ips", report(CRASH), 1)
        printed = self.printed()
        self.assertIn("cut.ips can't be read", printed)
        self.assertIn("SIGBUS", printed)

    def test_no_report_is_said(self):
        self.assertIn("No program crashed in the last 5 minutes", self.printed())


if __name__ == "__main__":
    unittest.main()
