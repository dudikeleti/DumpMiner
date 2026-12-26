# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of big_dumps.py: python3 -m unittest discover -s .github/scripts"""

import contextlib
import io
import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

from big_dumps import evaluation_problems, explain_misses, main, missed_rules, private_bytes, processes_under


def case(**overrides) -> dict:
    found = {"problem": "memory-growth", "subjects": [{"kind": "field", "id": "Cache.Items"}], "foundBy": ["DM0101"], "missedBy": []}
    return {
        "case": "cache.net11.0",
        "status": "complete",
        "error": None,
        "expected": [found],
        "findings": [
            {"findingId": "F1", "ruleId": "DM0101", "problem": "memory-growth", "verdict": "hit"},
            {"findingId": "F2", "ruleId": "DM0102", "problem": "large-retention", "verdict": "tolerated"},
        ],
    } | overrides


class EvaluationTests(unittest.TestCase):
    def test_a_case_found_right_has_no_problems(self):
        self.assertEqual(evaluation_problems([case()]), [])

    def test_a_missed_finding_names_its_problem_subjects_and_rules(self):
        missed = {"problem": "memory-growth", "subjects": [{"kind": "field", "id": "Cache.Items"}, {"kind": "type", "id": "Item"}], "foundBy": [], "missedBy": ["DM0101"]}
        self.assertEqual(
            evaluation_problems([case(expected=[missed], findings=[])]),
            ["cache.net11.0: memory-growth (Cache.Items, Item) missed by DM0101"],
        )

    def test_a_finding_with_the_wrong_subjects_or_problem_is_a_problem(self):
        findings = [
            {"findingId": "F1", "ruleId": "DM0101", "problem": "memory-growth", "verdict": "hit"},
            {"findingId": "F2", "ruleId": "DM0102", "problem": "large-retention", "verdict": "wrong-subjects"},
            {"findingId": "F3", "ruleId": "DM0003", "problem": "deadlock", "verdict": "unexpected"},
            {"findingId": "F4", "ruleId": "DM0101", "problem": "memory-growth", "verdict": "duplicate"},
        ]
        self.assertEqual(
            evaluation_problems([case(findings=findings)]),
            ["cache.net11.0: DM0102 F2 (large-retention) is wrong-subjects", "cache.net11.0: DM0003 F3 (deadlock) is unexpected"],
        )

    def test_an_analysis_that_did_not_complete_is_a_problem(self):
        self.assertEqual(
            evaluation_problems([case(status="failed", error="engine crashed", expected=[], findings=[])]),
            ["cache.net11.0: the analysis is failed: engine crashed"],
        )

    def test_a_miss_is_explained_by_what_each_rule_that_missed_concluded_and_found(self):
        missed = {"problem": "memory-growth", "subjects": [{"kind": "field", "id": "Cache.Items"}], "foundBy": [], "missedBy": ["DM0101", "DM0107"]}
        analysis = {
            "rules": [
                {"ruleId": "DM0101", "outcome": "found", "message": None, "findingIds": ["F1"]},
                {"ruleId": "DM0102", "outcome": "found", "message": None, "findingIds": ["F2"]},
                {"ruleId": "DM0107", "outcome": "ruled-out", "message": "No MemoryCache is live on the heap.", "findingIds": []},
            ],
            "findings": [
                {"id": "F1", "message": {"text": "Nothing was ever removed from Cache.Others."}, "subjects": [{"kind": "field", "id": "Cache.Others"}]},
                {"id": "F2", "message": {"text": "Cache.Items keeps 1 GiB alive."}, "subjects": [{"kind": "field", "id": "Cache.Items"}]},
            ],
        }
        rules = missed_rules([case(expected=[missed], findings=[])])
        self.assertEqual(rules, {"DM0101", "DM0107"})
        self.assertEqual(
            explain_misses(rules, analysis),
            [
                "DM0101 found: ",
                "  F1: Nothing was ever removed from Cache.Others. [Cache.Others]",
                "DM0107 ruled-out: No MemoryCache is live on the heap.",
            ],
        )


class RunTests(unittest.TestCase):
    def measure(self, folder: str, script: str, *limits: str) -> tuple[int, dict]:
        results = os.path.join(folder, "results.jsonl")
        with contextlib.redirect_stdout(io.StringIO()):
            code = main(["run", "--name", "step", "--results", results, "--stdout", os.path.join(folder, "out.json"), *limits, "--", sys.executable, "-c", script])
        with open(results, encoding="utf-8") as recorded:
            return code, json.loads(recorded.readlines()[-1])

    def test_a_command_within_its_limits_has_no_problems(self):
        with tempfile.TemporaryDirectory() as folder:
            code, result = self.measure(folder, "print('{\"status\": \"complete\"}')", "--max-seconds", "60", "--max-private-mb", "10000", "--status", "complete")
        self.assertEqual(code, 0)
        self.assertEqual(result["exitCode"], 0)
        self.assertEqual(result["problems"], [])

    def test_a_failure_a_wrong_status_and_a_passed_limit_are_each_recorded_and_the_next_step_still_runs(self):
        with tempfile.TemporaryDirectory() as folder:
            code, result = self.measure(
                folder, "import time; time.sleep(1.2); print('{\"status\": \"partial\"}'); raise SystemExit(3)", "--max-seconds", "1", "--status", "complete")
        self.assertEqual(code, 0)
        self.assertEqual(result["exitCode"], 3)
        self.assertEqual(len(result["problems"]), 3)
        self.assertEqual(result["problems"][0], "exited with 3")
        self.assertRegex(result["problems"][1], r"^took 1\.\d s, more than the limit of 1 s$")
        self.assertEqual(result["problems"][2], "reported status partial, not complete")

    def test_output_that_is_not_a_json_object_has_no_status(self):
        with tempfile.TemporaryDirectory() as folder:
            _, result = self.measure(folder, "print('[1, 2]')", "--status", "complete")
        self.assertEqual(result["problems"], ["reported status None, not complete"])

    def test_the_private_memory_of_child_processes_counts(self):
        child = "import subprocess, sys; subprocess.run([sys.executable, '-c', 'import time; b = bytearray(200 << 20); time.sleep(5)'])"
        with subprocess.Popen([sys.executable, "-c", child]) as parent:
            try:
                deadline = time.monotonic() + 10
                while time.monotonic() < deadline:
                    pids = processes_under(parent.pid)
                    if len(pids) == 2 and sum(private_bytes(pid) for pid in pids) > 200 << 20:
                        break
                    time.sleep(0.1)
                self.assertEqual(len(pids), 2)
                self.assertGreater(sum(private_bytes(pid) for pid in pids), 200 << 20)
            finally:
                for pid in reversed(processes_under(parent.pid)):
                    os.kill(pid, 9)


class IdleTests(unittest.TestCase):
    # Answers each request after a notification, holds 200 MB with the answer to analyze, and keeps 100 MB of them.
    ENGINE = """
import json, sys, time
for line in sys.stdin:
    request = json.loads(line)
    print(json.dumps({"method": "progress"}), flush=True)
    kept, left = (bytearray(100 << 20), bytearray(100 << 20)) if request["method"] == "analyze" else (None, None)
    outcome = {"error": {"message": "Dump not found."}} if request["params"].get("path") == "missing" else {"result": {}}
    print(json.dumps({"id": request["id"]} | outcome), flush=True)
    time.sleep(0.5)
    left = None
"""

    def measure(self, engine: str, dump: str, limit: int) -> dict:
        with tempfile.TemporaryDirectory() as folder, mock.patch("big_dumps.IDLE_SECONDS", 1), contextlib.redirect_stdout(io.StringIO()):
            results = os.path.join(folder, "results.jsonl")
            self.assertEqual(main(["idle", "--name", "idle", "--results", results, "--dump", dump, "--max-private-mb", str(limit), "--", sys.executable, "-c", engine]), 0)
            with open(results, encoding="utf-8") as recorded:
                return json.loads(recorded.read())

    def test_the_memory_that_the_engine_keeps_counts_and_not_what_it_had_with_the_answer(self):
        result = self.measure(self.ENGINE, "app.dmp", 180)
        self.assertEqual(result["problems"], [])
        self.assertGreaterEqual(result["peakPrivateMB"], 100)
        self.assertEqual(result["exitCode"], 0)

    def test_an_engine_that_keeps_more_than_the_limit_is_a_problem(self):
        result = self.measure(self.ENGINE, "app.dmp", 90)
        self.assertRegex(result["problems"][0], r"^kept 1\d\d MB of private memory, more than the limit of 90 MB$")

    def test_a_request_that_fails_and_an_engine_that_ends_are_problems(self):
        self.assertEqual(self.measure(self.ENGINE, "missing", 180)["problems"], ["open: Dump not found."])
        self.assertEqual(self.measure("raise SystemExit(3)", "app.dmp", 180)["problems"], ["open: the engine ended"])


class CheckTests(unittest.TestCase):
    def check(self, *records: dict) -> tuple[int, str]:
        with tempfile.TemporaryDirectory() as folder:
            results = os.path.join(folder, "results.jsonl")
            summary = os.path.join(folder, "summary.md")
            with open(results, "w", encoding="utf-8") as out:
                out.writelines(json.dumps(r) + "\n" for r in records)
            with mock.patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": summary}), contextlib.redirect_stdout(io.StringIO()):
                code = main(["check", "--results", results])
            with open(summary, encoding="utf-8") as written:
                return code, written.read()

    @staticmethod
    def record(name: str, *problems: str) -> dict:
        return {"name": name, "seconds": 41.2, "peakPrivateMB": 2048, "peakMappedMB": 0, "exitCode": 0, "maxSeconds": 150, "maxPrivateMB": 5000, "problems": list(problems)}

    def test_passes_when_every_command_kept_its_limits(self):
        code, summary = self.check(self.record("analyze"), self.record("retained"))
        self.assertEqual(code, 0)
        self.assertIn("| analyze | 41.2 s | 150 s | 2,048 MB | 5,000 MB | 0 MB | ok |", summary)

    def test_fails_when_any_command_failed_or_passed_a_limit(self):
        code, summary = self.check(self.record("analyze"), self.record("retained", "exited with 1"))
        self.assertEqual(code, 1)
        self.assertIn("| retained | 41.2 s | 150 s | 2,048 MB | 5,000 MB | 0 MB | exited with 1 |", summary)

    def test_the_table_starts_after_a_heading_so_it_does_not_join_a_table_above_it(self):
        _, summary = self.check(self.record("analyze"))
        self.assertTrue(summary.startswith("\n## Time and memory\n\n| Command |"))


if __name__ == "__main__":
    unittest.main()
