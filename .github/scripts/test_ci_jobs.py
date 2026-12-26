# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of ci_jobs.py: python3 -m unittest discover -s .github/scripts"""

import unittest

from ci_jobs import ALL_SYSTEMS, DESKTOP, DOCS, ENGINE, EVERY_JOB, Jobs, area, choose


class AreaTests(unittest.TestCase):
    def test_documentation_that_nothing_reads(self):
        for path in [
            "README.md",
            "CONTRIBUTING.md",
            "docs/cli.md",
            "docs/adr/0015-public-repository.md",
            "docs/images/report.png",
            "skills/dumpminer/SKILL.md",
            "corpus/README.md",
            "schemas/README.md",
            "desktop/README.md",
            ".github/PULL_REQUEST_TEMPLATE.md",
            ".github/ISSUE_TEMPLATE/bug.yml",
        ]:
            with self.subTest(path):
                self.assertEqual(area(path), DOCS)

    def test_the_desktop_app(self):
        for path in [
            "desktop/src/report/report.tsx",
            "desktop/e2e/app.spec.ts",
            "desktop/src-tauri/src/main.rs",
            "desktop/package-lock.json",
            "desktop/scripts/launch-budgets.json",
            "desktop/src/help/topic.md",
        ]:
            with self.subTest(path):
                self.assertEqual(area(path), DESKTOP)

    def test_everything_that_can_change_the_engine_or_its_checks(self):
        for path in [
            "docs/rules/DM0001.md",
            "docs/rules/README.md",
            "docs/practice.md",
            "src/DumpMiner.Core/Analysis/AnalysisReport.cs",
            "src/DumpMiner.AI/Prompt.cs",
            "tests/golden/1.0/analysis-report.json",
            "tests/DumpMiner.Mcp.Tests/output-inventory.txt",
            "schemas/1.0/analysis-report.schema.json",
            "corpus/DumpMiner.Corpus/Program.cs",
            "global.json",
            "Directory.Packages.props",
            ".editorconfig",
            ".github/workflows/ci.yml",
            ".github/scripts/ci_jobs.py",
            "LICENSE",
            "a-file-no-rule-names.txt",
        ]:
            with self.subTest(path):
                self.assertEqual(area(path), ENGINE)


class ChooseTests(unittest.TestCase):
    def test_an_engine_change_runs_every_job(self):
        self.assertEqual(choose(["desktop/src/app.tsx", "docs/cli.md", "src/DumpMiner.Cli/CliApp.cs"]), EVERY_JOB)

    def test_a_desktop_change_runs_the_desktop_jobs_only(self):
        self.assertEqual(choose(["desktop/src/app.tsx", "desktop/e2e/app.spec.ts"]), Jobs([], corpus=False, desktop=True, tool=False))

    def test_a_documentation_change_builds_on_linux_only(self):
        self.assertEqual(choose(["docs/cli.md", "README.md"]), Jobs(["ubuntu-latest"], corpus=False, desktop=False, tool=False))

    def test_desktop_and_documentation_changes_run_both_choices(self):
        self.assertEqual(choose(["desktop/src/app.tsx", "docs/desktop.md"]), Jobs(["ubuntu-latest"], corpus=False, desktop=True, tool=False))

    def test_no_listed_change_runs_every_job(self):
        self.assertEqual(choose([]), EVERY_JOB)

    def test_the_tool_package_runs_with_the_engine_only(self):
        self.assertTrue(choose(["src/DumpMiner.Cli/PACKAGE.md"]).tool)
        self.assertTrue(choose([".github/scripts/mcp_handshake.py"]).tool)
        self.assertFalse(choose(["desktop/scripts/notices.mjs", "CHANGELOG.md"]).tool)

    def test_outputs(self):
        self.assertEqual(
            EVERY_JOB.outputs(),
            {"build": "true", "build-systems": '["ubuntu-latest", "windows-latest", "macos-latest"]', "corpus": "true", "desktop": "true", "tool": "true"},
        )
        self.assertEqual(
            Jobs([], corpus=False, desktop=True, tool=False).outputs(),
            {"build": "false", "build-systems": "[]", "corpus": "false", "desktop": "true", "tool": "false"},
        )
        self.assertEqual(ALL_SYSTEMS, ["ubuntu-latest", "windows-latest", "macos-latest"])


if __name__ == "__main__":
    unittest.main()
