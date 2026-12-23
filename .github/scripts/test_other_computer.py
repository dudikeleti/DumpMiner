# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of other_computer.py: python3 -m unittest discover -s .github/scripts"""

import contextlib
import io
import json
import pathlib
import tempfile
import unittest

from other_computer import command_of, comparable, compare, differences, program_methods

REPORT = {
    "tool": {"version": "1.0"},
    "dump": {
        "path": "/home/writer/dump.dmp",
        "bytes": 10,
        "symbolNotes": ["No symbol server has libc.so.6."],
        "runtimes": [{"version": "11.0.0", "dac": {"path": "/usr/share/dotnet/libmscordaccore.so", "source": "local"}}],
    },
    "modules": [{"name": "App.dll", "source": "local-file", "note": "Its code is in a file on this machine."}],
    "images": [
        {
            "name": "App.dll",
            "sourcePath": "/srv/app/App.dll",
            "headers": {"checkSum": "0x00000001"},
            "signature": {"tableSize": 100, "held": True, "certificateType": "PKCS_SIGNED_DATA"},
            "notes": ["The dump lacks the metadata.", "Found app.dll/12/app.dll in the symbol cache."],
        }
    ],
    "rules": [{"ruleId": "DM0001", "durationMs": 12}],
    "timing": {"totalMs": 300},
}


def changed(change) -> dict:
    report = json.loads(json.dumps(REPORT))
    change(report)
    return report


class ComparableTests(unittest.TestCase):
    def same(self, change) -> bool:
        return comparable(REPORT) == comparable(changed(change))

    def test_where_and_when_the_tool_ran_does_not_count(self):
        for name, change in {
            "tool": lambda report: report["tool"].update(version="2.0"),
            "path": lambda report: report["dump"].update(path="C:\\dumps\\dump.dmp"),
            "dac": lambda report: report["dump"]["runtimes"][0]["dac"].update(path="C:\\cache\\mscordaccore.dll", source="symbol-server"),
            "notes": lambda report: report["dump"].update(symbolNotes=[]),
            "duration": lambda report: report["rules"][0].update(durationMs=99),
            "timing": lambda report: report["timing"].update(totalMs=1),
        }.items():
            with self.subTest(name):
                self.assertTrue(self.same(change))

    def test_the_copy_of_a_file_does_not_count(self):
        self.assertTrue(self.same(lambda report: report["modules"][0].update(source="program-folder", note="Its code is in a file in the program's folder.")))
        self.assertTrue(self.same(lambda report: report["images"][0].update(sourcePath="C:\\cache\\app.dll")))
        self.assertTrue(self.same(lambda report: report["images"][0]["notes"].append("Downloaded app.dll/12/app.dll from symbols.example.")))
        self.assertTrue(self.same(lambda report: report["images"][0]["notes"].append("Tried to download app.dll/12/app.dll from symbols.example again after a failure: reset")))

    def test_another_copy_of_the_same_build_does_not_count_when_what_it_differs_in_is_the_dumps(self):
        note = "C:\\cache\\app.dll has the same build but is not the very file the process loaded: its header's CheckSum is 0x2, not 0x1."

        def other_copy(report: dict) -> None:
            report["images"][0]["notes"].append(note)
            report["images"][0]["signature"] = {"tableSize": 100, "held": False}

        self.assertTrue(self.same(other_copy))
        self.assertFalse(self.same(lambda report: report["images"][0]["headers"].update(checkSum="0x00000002")))
        self.assertFalse(self.same(lambda report: report["images"][0]["signature"].update(tableSize=108)))

    def test_what_the_dump_holds_counts(self):
        for name, change in {
            "value": lambda report: report["dump"].update(bytes=11),
            "version": lambda report: report["dump"]["runtimes"][0].update(version=None),
            "text": lambda report: report["modules"][0].update(note="Its code is missing."),
            "source": lambda report: report["modules"][0].update(source="missing"),
            "note on an image": lambda report: report["images"][0]["notes"].pop(0),
            "another file": lambda report: report["images"][0].update(sourcePath="/srv/app/Other.dll"),
            "missing item": lambda report: report["modules"].clear(),
            "missing property": lambda report: report["modules"][0].pop("name"),
        }.items():
            with self.subTest(name):
                self.assertFalse(self.same(change))


def compare_quietly(writer: pathlib.Path, reader: pathlib.Path, other_system: bool = False) -> int:
    with contextlib.redirect_stdout(io.StringIO()):
        return compare(writer, reader, other_system)


class CompareTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.writer, self.reader = (pathlib.Path(folder.name) / side for side in ("writer", "reader"))
        for side in (self.writer, self.reader):
            side.mkdir()

    def write(self, side: pathlib.Path, name: str, report: dict) -> None:
        (side / name).write_text(json.dumps(report), encoding="utf-8")

    def result(self) -> tuple[int, str]:
        with contextlib.redirect_stdout(io.StringIO()) as output:
            return compare(self.writer, self.reader), output.getvalue()

    def test_equal_reports_pass(self):
        for side in (self.writer, self.reader):
            self.write(side, "deadlock.net11.0.analyze.json", REPORT)
        code, output = self.result()
        self.assertEqual(code, 0)
        self.assertIn("| analyze | 1 | 0 |", output)

    def test_a_different_value_fails_and_is_named(self):
        self.write(self.writer, "deadlock.net11.0.stack-7.json", REPORT)
        self.write(self.reader, "deadlock.net11.0.stack-7.json", changed(lambda report: report["dump"].update(bytes=11)))
        code, output = self.result()
        self.assertEqual(code, 1)
        self.assertIn("| stack | 1 | 1 |", output)
        self.assertIn("stack .dump.bytes: 1 in 1 reports", output)

    def test_a_failed_download_is_named_beside_the_difference_it_may_explain(self):
        failure = "Could not download libc.so/1/libc.so from symbols.example: reset."

        def without_the_file(report: dict) -> None:
            report["dump"].update(symbolNotes=["Downloaded a.dll/1/a.dll from symbols.example.", failure])
            report["modules"][0].update(source="missing")

        for name in ("deadlock.net11.0.analyze.json", "deadlock.net11.0.threads.json"):
            self.write(self.writer, name, REPORT)
        self.write(self.reader, "deadlock.net11.0.analyze.json", changed(without_the_file))
        self.write(self.reader, "deadlock.net11.0.threads.json", changed(lambda report: report["dump"].update(symbolNotes=[failure])))
        code, output = self.result()
        self.assertEqual(code, 1)
        self.assertEqual([line for line in output.splitlines() if "download" in line], [f"deadlock.net11.0.analyze.json: a download failed here: {failure}"])

    def test_assemblies_the_process_never_loaded_count_only_on_the_same_system(self):
        note = "The process had not loaded the assembly System.Xml, which the module's code names, so it was read on this machine."
        for side, notes, read, code in (
            (self.writer, [note, "Optimized."], [{"name": "System.Xml"}], "return 1;"),
            (self.reader, ["Neither the dump nor this machine holds System.Xml.", "Optimized."], [], "return 1;"),
        ):
            self.write(side, "deadlock.net11.0.csharp-0.json", {"code": code, "notes": notes, "readOnThisMachine": read})
        self.assertEqual(compare_quietly(self.writer, self.reader), 1)
        self.assertEqual(compare_quietly(self.writer, self.reader, other_system=True), 0)

        self.write(self.reader, "deadlock.net11.0.csharp-0.json", {"code": "return 2;", "notes": ["Optimized."], "readOnThisMachine": []})
        self.assertEqual(compare_quietly(self.writer, self.reader, other_system=True), 1)

    def test_a_report_that_only_one_side_has_fails(self):
        self.write(self.writer, "deadlock.net11.0.info.json", REPORT)
        _, found = differences(self.writer, self.reader)
        self.assertEqual(list(found), [("info", "(the report)")])
        self.assertEqual(self.result()[0], 1)

    def test_nothing_to_compare_fails(self):
        self.assertEqual(self.result()[0], 1)


class ReadTests(unittest.TestCase):
    def test_the_command_of_a_report(self):
        for report, command in {
            "async-hang.net10.0.analyze.json": "analyze",
            "async-hang.net10.0.sync-blocks.json": "sync-blocks",
            "async-hang.net10.0.stack-12.json": "stack",
            "corpus.eval.json": "eval",
        }.items():
            with self.subTest(report):
                self.assertEqual(command_of(report), command)

    def test_the_programs_own_methods_each_once(self):
        frames = [
            {"kind": "native", "module": "libc.so.6", "method": None},
            {"kind": "managed", "module": "DumpMiner.Corpus.dll", "method": {"methodDesc": "0x20"}},
            {"kind": "managed", "module": "System.Private.CoreLib.dll", "method": {"methodDesc": "0x30"}},
            {"kind": "managed", "module": "DumpMiner.Corpus.dll", "method": {"methodDesc": "0x10"}},
            {"kind": "managed", "module": "DumpMiner.Corpus.dll", "method": {"methodDesc": "0x20"}},
        ]
        self.assertEqual(program_methods([{"frames": {"items": frames}}, {"frames": None}]), ["0x20", "0x10"])


if __name__ == "__main__":
    unittest.main()
