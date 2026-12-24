# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of practice_dump.py: python3 -m unittest discover -s .github/scripts"""

import copy
import json
import os
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest import mock

from practice_dump import PROGRAM, SOURCE, PracticeError, commands_and_quotes, misquotes, mistakes, pack, traces

# What `dumpminer eval --json` writes of the dump, without what the script does not read.
RIGHT = {
    "cases": [
        {
            "status": "complete",
            "error": None,
            "expected": [{"problem": "unhandled-exception", "foundBy": ["DM0002"]}, {"problem": "missing-value", "foundBy": ["DM0015"]}],
            "findings": [{"ruleId": "DM0001", "verdict": "tolerated"}, {"ruleId": "DM0002", "verdict": "hit"}, {"ruleId": "DM0015", "verdict": "hit"}],
            "crashes": [
                {
                    "verdict": "right",
                    "originFound": True,
                    "named": ["field TeaShop.Order.Customer"],
                    "unexpected": [],
                    "comparison": {"verdict": "right", "traits": ["value Source"], "found": ["value Source"], "mistakes": []},
                    "usage": {"silent": False, "unchecked": ["A", "B"], "reported": ["B", "A"], "wrong": [], "settersMissed": [], "writersMissed": [], "makersWrong": []},
                }
            ],
        }
    ]
}

PAGE = """\
# Practise

```shell
dumpminer analyze dump.dmp --program program
```

> order.Customer was null.
>
> The null came from:
>
> - the Order at 0x…

```shell
cd elsewhere
dumpminer query dump.dmp --where "Customer = null"
```

> | Marketplace | 26 | 0x… |

```text
dumpminer rules
```
"""
ANALYSIS = "### F1. order.Customer was null.\n\nThread 1\n\nThe null came from:\n\n- the Order at 0x7f3881d51e98\n"
QUERY = "| Source | Objects | One |\n| Marketplace | 26 | 0x7f3881d51e98 |\n"


class TracesTests(unittest.TestCase):
    ENVIRONMENT = {"_": "x", "HOME": "/home/ada", "GITHUB_TOKEN": "ghs_0123456789", "SHORT_KEY": "abc"}

    def found(self, dump: bytes, host: str = "runner-host") -> list[str]:
        return traces(dump, self.ENVIRONMENT, ["/home/ada", "/"], host)

    def test_a_dump_of_a_process_of_its_own_holds_none(self):
        self.assertEqual(self.found(b"\0DOTNET_DbgMiniDumpType=2\0SEEHOME=1\0_=\0abc / runner"), [])

    def test_a_variable_is_named(self):
        self.assertEqual(self.found(b"\0A=1\0HOME=/root\0"), ["the environment variable HOME"])

    def test_a_secret_is_found_in_either_encoding_and_not_told(self):
        for encoding in ("utf-8", "utf-16-le"):
            with self.subTest(encoding):
                self.assertEqual(self.found(b"\1" + "ghs_0123456789".encode(encoding)), ["the value of GITHUB_TOKEN"])

    def test_a_folder_and_the_computers_name_are_found(self):
        self.assertEqual(self.found("/home/ada/a.dll".encode("utf-16-le") + b"runner-host"), ["the folder /home/ada", "the computer's name, runner-host"])

    def test_a_short_name_of_a_computer_is_a_part_of_many_words(self):
        self.assertEqual(self.found(b"vm_area", host="vm"), [])


class PackTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.case = Path(temporary.name, "tea-shop.net10.0")
        (self.case / "program").mkdir(parents=True)
        (self.case / "dump.dmp").write_bytes(b"\x7fELF" + bytes(1000))
        (self.case / "labels.json").write_text(json.dumps({"generator": {"version": "2.3.0+0123abc"}}))
        for file in PROGRAM:
            (self.case / "program" / file).write_text(file)
        self.zip = Path(temporary.name, "practice.zip")
        dotnet = Path(temporary.name, "dotnet")
        dotnet.mkdir()
        for file in ["LICENSE.txt", "ThirdPartyNotices.txt"]:
            (dotnet / file).write_text(file)
        runtime = mock.patch("practice_dump.dotnet_folder", return_value=dotnet)
        runtime.start()
        self.addCleanup(runtime.stop)

    def test_the_zip_has_one_folder_with_all_that_a_reader_needs(self):
        self.assertEqual(pack(self.case, self.zip), self.zip.stat().st_size)
        with zipfile.ZipFile(self.zip) as archive:
            names = ["README.txt", "LICENSE.txt", "dotnet/LICENSE.txt", "dotnet/ThirdPartyNotices.txt", "dump.dmp", "labels.json", *(f"program/{file}" for file in PROGRAM)]
            self.assertEqual(archive.namelist(), [f"tea-shop/{name}" for name in names])
            self.assertIn("/blob/0123abc/docs/practice.md\n", archive.read("tea-shop/README.txt").decode())

    def test_a_file_that_tells_of_the_computer_is_not_packed(self):
        (self.case / "program" / "TeaShop.pdb").write_text(f"{SOURCE}/corpus/TeaShop/Program.cs")
        with self.assertRaisesRegex(PracticeError, "program/TeaShop.pdb holds the folder "):
            pack(self.case, self.zip)
        self.assertFalse(self.zip.exists())

    def test_a_dump_with_the_environment_is_not_packed(self):
        (self.case / "dump.dmp").write_bytes(b"\0PRACTICE_TEST=1\0")
        with mock.patch.dict(os.environ, PRACTICE_TEST="1"), self.assertRaisesRegex(PracticeError, "dump.dmp holds the environment variable PRACTICE_TEST"):
            pack(self.case, self.zip)

    def test_a_file_more_or_less_is_not_packed(self):
        (self.case / "program" / "secrets.json").write_text("{}")
        with self.assertRaisesRegex(PracticeError, "secrets.json"):
            pack(self.case, self.zip)

    def test_a_zip_too_large_to_download_without_a_thought_fails(self):
        with mock.patch("practice_dump.LARGEST", 100), self.assertRaisesRegex(PracticeError, "more than 100"):
            pack(self.case, self.zip)


class MistakesTests(unittest.TestCase):
    def test_every_answer_and_nothing_else_is_right(self):
        self.assertEqual(mistakes(RIGHT), [])

    def test_whatever_differs_is_a_mistake(self):
        def case(**changes):
            return lambda c: c.update(changes)

        def crash(part=None, **changes):
            return lambda c: (c["crashes"][0][part] if part else c["crashes"][0]).update(changes)

        for change, message in [
            (case(status="failed", error="no DAC"), "failed: no DAC"),
            (case(expected=[]), "no answers"),
            (case(expected=[{"problem": "deadlock", "foundBy": []}]), "deadlock was not found"),
            (case(findings=[{"ruleId": "DM0100", "verdict": "false-positive"}]), "DM0100 is no answer"),
            (crash(verdict="wrong"), "what was null is wrong"),
            (crash(verdict="silent", named=[]), "what was null is silent"),
            (crash(originFound=False), "what was null"),
            (crash(unexpected=["field X"]), "what was null"),
            (crash("comparison", verdict="wrong"), "the comparison is wrong"),
            (crash("comparison", found=[]), "the comparison is right"),
            (crash("usage", reported=["A"]), "without a check"),
            (crash("usage", silent=True), "without a check"),
            (crash("usage", wrong=["C"]), r"wrong has \['C'\]"),
            (crash("usage", writersMissed=["D"]), r"writersMissed has \['D'\]"),
        ]:
            with self.subTest(message):
                evaluation = copy.deepcopy(RIGHT)
                change(evaluation["cases"][0])
                self.assertRegex("; ".join(mistakes(evaluation)), message)


class PageTests(unittest.TestCase):
    def test_the_commands_and_quotes_of_a_page(self):
        commands, quotes = commands_and_quotes(PAGE)
        self.assertEqual(commands, [["analyze", "dump.dmp", "--program", "program"], ["query", "dump.dmp", "--where", "Customer = null"]])
        self.assertEqual(quotes, [["order.Customer was null.", "The null came from:", "- the Order at 0x…"], ["| Marketplace | 26 | 0x… |"]])

    def test_a_page_quotes_its_commands(self):
        self.assertEqual(misquotes(*commands_and_quotes(PAGE), [ANALYSIS, QUERY]), [])

    def test_a_changed_line_a_changed_order_and_a_command_without_a_quote_are_mistakes(self):
        commands, quotes = commands_and_quotes(PAGE)
        for analysis, query, count in [
            (ANALYSIS.replace("was null", "was zero"), QUERY, 2),
            ("\n".join(reversed(ANALYSIS.splitlines())), QUERY, 2),
            (ANALYSIS, QUERY.replace("26", "27"), 2),
            (ANALYSIS, ANALYSIS + QUERY, 0),
        ]:
            with self.subTest(analysis=analysis, query=query):
                self.assertEqual(len(misquotes(commands, quotes, [analysis, query])), count)

    def test_a_word_is_no_line(self):
        self.assertEqual(len(misquotes([["rules"]], [["null."]], ["was nonnull."])), 2)

    def test_the_page_has_commands_and_quotes(self):
        commands, quotes = commands_and_quotes((SOURCE / "docs/practice.md").read_text(encoding="utf-8"))
        self.assertGreaterEqual(len(commands), 5)
        self.assertGreaterEqual(len(quotes), len(commands))
        self.assertEqual(misquotes([], [], []), ["the page has no command, or no quote"])


if __name__ == "__main__":
    unittest.main()
