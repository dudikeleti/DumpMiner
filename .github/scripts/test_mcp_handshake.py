# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Tests of mcp_handshake.py, against a fake server: python3 -m unittest discover -s .github/scripts"""

import contextlib
import io
import sys
import unittest

import mcp_handshake
from mcp_handshake import CORE_TOOLS, HandshakeError, check_rules, check_tools, handshake, main

# A server that answers as dumpminer mcp does. Its first argument says how it misbehaves, its second lists its tools.
FAKE_SERVER = r"""
import json, sys, time

mode, tools = sys.argv[1], sys.argv[2].split(",")

def send(message):
    sys.stdout.write(json.dumps(message) + "\n")
    sys.stdout.flush()

def document(**properties):
    return {"structuredContent": {"schemaVersion": "1.0", **properties}, "content": [{"type": "text", "text": "data"}]}

for line in sys.stdin:
    message = json.loads(line)
    if "method" not in message or "id" not in message:
        continue
    method, params = message["method"], message.get("params", {})
    if method == "initialize":
        if mode == "chatty":
            send({"jsonrpc": "2.0", "method": "notifications/message", "params": {"level": "info", "data": "hello"}})
            send({"jsonrpc": "2.0", "id": "server-1", "method": "roots/list"})
        result = {"protocolVersion": params["protocolVersion"], "capabilities": {"tools": {}}, "serverInfo": {"name": "fake", "version": "1"}}
    elif method == "tools/list":
        result = {"tools": [{"name": name, "inputSchema": {"type": "object"}} for name in tools]}
    elif params["name"] == "list_rules":
        result = document(rules=[{"id": "DM1" if mode == "bad-rule" else "DM0001"}])
    elif params["name"] == "open_dump":
        result = document(handle="h-1")
    elif params["name"] == "analyze_dump":
        result = ({"isError": True, "content": [{"type": "text", "text": "the engine crashed"}]} if mode == "failed-analysis"
                  else document(handle="h-1", status="complete", verdict={"kind": "diagnosed", "text": "A deadlock."}, rules=[{}]))
    else:
        result = document(handle="h-1")
    send({"jsonrpc": "2.0", "id": message["id"], "result": result})

if mode == "hang":
    time.sleep(60)
sys.exit(3 if mode == "exit-3" else 0)
"""


def run(mode: str = "good", tools: set[str] = CORE_TOOLS, dump: str | None = None) -> list[str]:
    lines = []
    handshake([sys.executable, "-I", "-c", FAKE_SERVER, mode, ",".join(sorted(tools))], dump, log=lines.append)
    return lines


class HandshakeTests(unittest.TestCase):
    def test_a_server_that_answers_passes(self):
        lines = run()
        self.assertEqual(lines[0], f"initialize: fake 1, protocol {mcp_handshake.PROTOCOL_VERSION}")
        self.assertIn(f"tools/list: {len(CORE_TOOLS)} tools", lines)
        self.assertIn("list_rules: 1 rules, schema 1.0", lines)
        self.assertFalse(any(line.startswith("open_dump") for line in lines))
        self.assertEqual(lines[-1], "The server exited with 0 once its input closed.")

    def test_a_dump_is_opened_analysed_and_closed(self):
        lines = run(dump="app.dmp")
        self.assertIn("open_dump: h-1", lines)
        self.assertIn("analyze_dump: complete, diagnosed: A deadlock.", lines)
        self.assertIn("close_dump: closed", lines)

    def test_notifications_and_requests_of_the_server_are_passed_over(self):
        self.assertEqual(run("chatty")[-1], "The server exited with 0 once its input closed.")

    def test_a_missing_tool_fails(self):
        with self.assertRaisesRegex(HandshakeError, "lacks open_dump"):
            run(tools=CORE_TOOLS - {"open_dump"})

    def test_a_tool_that_needs_an_option_fails(self):
        with self.assertRaisesRegex(HandshakeError, "offers save_object"):
            run(tools=CORE_TOOLS | {"save_object"})

    def test_a_failed_call_fails_with_its_text(self):
        with self.assertRaisesRegex(HandshakeError, "analyze_dump failed: the engine crashed"):
            run("failed-analysis", dump="app.dmp")

    def test_a_rule_without_an_id_fails(self):
        with self.assertRaisesRegex(HandshakeError, "with the ID 'DM1'"):
            run("bad-rule")

    def test_a_server_that_does_not_exit_fails(self):
        timeout = mcp_handshake.EXIT_TIMEOUT
        mcp_handshake.EXIT_TIMEOUT = 1
        try:
            with self.assertRaisesRegex(HandshakeError, "did not exit within 1 s"):
                run("hang")
        finally:
            mcp_handshake.EXIT_TIMEOUT = timeout

    def test_a_server_that_exits_with_an_error_fails(self):
        with self.assertRaisesRegex(HandshakeError, "exited with 3"):
            run("exit-3")

    def test_a_server_that_does_not_start_fails(self):
        with self.assertRaisesRegex(HandshakeError, "closed its output before it answered initialize"):
            handshake([sys.executable, "-I", "-c", "pass"], None, log=lambda line: None)


class CommandTests(unittest.TestCase):
    def test_a_command_of_several_arguments_is_started_with_mcp_after_them(self):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = main(["--dump", "app.dmp", sys.executable, "-I", "-c", FAKE_SERVER, "good", ",".join(CORE_TOOLS)])
        self.assertEqual(code, 0)
        self.assertIn("close_dump: closed", output.getvalue())

    def test_a_command_that_is_not_found_fails(self):
        output = io.StringIO()
        with contextlib.redirect_stderr(output):
            self.assertEqual(main(["no-such-dumpminer"]), 1)
        self.assertIn("no-such-dumpminer was not found", output.getvalue())


class CheckTests(unittest.TestCase):
    def test_tools(self):
        tools = [{"name": name, "inputSchema": {"type": "object"}} for name in CORE_TOOLS]
        self.assertEqual(check_tools(tools), [])
        self.assertEqual(check_tools(tools + [{"name": "extra"}]), ["extra has no input schema"])

    def test_rules(self):
        self.assertEqual(check_rules({"rules": [{"id": "DM0001"}, {"id": "DM0200"}]}), [])
        self.assertEqual(check_rules({"rules": []}), ["list_rules returned no rules"])


if __name__ == "__main__":
    unittest.main()
