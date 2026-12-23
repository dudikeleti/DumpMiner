# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Checks that a built dumpminer serves MCP as a client starts it.

usage: mcp_handshake.py [--dump <dump>] <command>...

The command is what starts dumpminer: its path, or several arguments, such as `dnx dumpminer --yes --`. The script
starts `<command>... mcp --offline` and speaks to it over standard input and output as an MCP client does: initialize
with a protocol version the server supports, notifications/initialized, tools/list (the core tools are there, and the
tools that need an option of the server are not), and a call of list_rules, which needs no dump. With a dump, also
open_dump, analyze_dump (the result has a verdict) and close_dump. Then it closes the server's input, as a client that
quits does, and the server must exit with 0.

Exits with 0 when every step passed, 1 otherwise. The server's own log goes to standard error.
"""

import argparse
import json
import os
import queue
import re
import shutil
import subprocess
import sys
import threading

PROTOCOL_VERSION = "2025-11-25"
CORE_TOOLS = {"open_dump", "analyze_dump", "get_finding", "get_evidence", "list_threads", "get_stack", "list_rules", "close_dump"}
# Offered only when the server runs with --write-files-to or --allow-reproduce.
OPT_IN_TOOLS = {"extract_modules", "save_object", "reproduce_exception"}
RULE_ID = re.compile(r"^DM\d{4}$")

# Seconds to wait for each answer, where an analysis walks the whole heap and every other call is quick, and for the
# server to exit once its input closes.
TIMEOUT = 60
ANALYSIS_TIMEOUT = 600
EXIT_TIMEOUT = 30


class HandshakeError(Exception):
    pass


def check_initialize(result: dict) -> list[str]:
    problems = []
    if result.get("protocolVersion") != PROTOCOL_VERSION:
        problems.append(f"the server answered protocol version {result.get('protocolVersion')!r}, not {PROTOCOL_VERSION}")
    if "tools" not in result.get("capabilities", {}):
        problems.append("the server does not declare the tools capability")
    if not result.get("serverInfo", {}).get("name"):
        problems.append("the server gives no name")
    return problems


def check_tools(tools: list[dict]) -> list[str]:
    names = {tool.get("name") for tool in tools}
    problems = []
    if missing := sorted(CORE_TOOLS - names):
        problems.append(f"tools/list lacks {', '.join(missing)}")
    if offered := sorted(OPT_IN_TOOLS & names):
        problems.append(f"tools/list offers {', '.join(offered)}, which a server started without options must not")
    for tool in tools:
        if tool.get("inputSchema", {}).get("type") != "object":
            problems.append(f"{tool.get('name')} has no input schema")
    return problems


def structured(result: dict, tool: str) -> dict:
    """The structured content of a tool result, which must not be an error."""
    if result.get("isError"):
        text = " ".join(item.get("text", "") for item in result.get("content", []))
        raise HandshakeError(f"{tool} failed: {text}")
    content = result.get("structuredContent")
    if not isinstance(content, dict) or not content.get("schemaVersion"):
        raise HandshakeError(f"{tool} returned no structured content with a schemaVersion")
    return content


def check_rules(catalog: dict) -> list[str]:
    rules = catalog.get("rules") or []
    if not rules:
        return ["list_rules returned no rules"]
    return [f"list_rules returned a rule with the ID {rule.get('id')!r}" for rule in rules if not RULE_ID.match(str(rule.get("id")))]


class Server:
    """A server process, spoken to with JSON-RPC messages, one per line."""

    def __init__(self, command: list[str]):
        self.process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        self.messages: queue.Queue = queue.Queue()
        self.next_id = 1
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _read(self):
        for line in self.process.stdout:
            if line.strip():
                self.messages.put(line)
        self.messages.put(None)

    def _send(self, message: dict):
        self.process.stdin.write(json.dumps(message).encode("utf-8") + b"\n")
        self.process.stdin.flush()

    def notify(self, method: str, params: dict | None = None):
        self._send({"jsonrpc": "2.0", "method": method, **({"params": params} if params is not None else {})})

    def request(self, method: str, params: dict, timeout: float = TIMEOUT) -> dict:
        request_id = self.next_id
        self.next_id += 1
        self._send({"jsonrpc": "2.0", "id": request_id, "method": method, "params": params})
        while True:
            try:
                line = self.messages.get(timeout=timeout)
            except queue.Empty:
                raise HandshakeError(f"no answer to {method} within {timeout} s") from None
            if line is None:
                raise HandshakeError(f"the server closed its output before it answered {method}, exit code {self.process.wait()}")
            try:
                message = json.loads(line)
            except json.JSONDecodeError:
                raise HandshakeError(f"the server wrote a line that is not JSON: {line[:200]!r}") from None
            if "method" in message:
                # A notification, such as a log message, or a request this client does not serve.
                if "id" in message:
                    self._send({"jsonrpc": "2.0", "id": message["id"], "error": {"code": -32601, "message": "Method not found"}})
                continue
            if message.get("id") != request_id:
                raise HandshakeError(f"an answer to request {message.get('id')} came while waiting for {method}")
            if "error" in message:
                raise HandshakeError(f"{method} failed: {message['error']}")
            return message["result"]

    def call(self, tool: str, arguments: dict, timeout: float = TIMEOUT) -> dict:
        return structured(self.request("tools/call", {"name": tool, "arguments": arguments}, timeout), tool)

    def close(self) -> int:
        """Closes the server's input, as a client that quits does, and waits for it to exit."""
        self.process.stdin.close()
        try:
            return self.process.wait(EXIT_TIMEOUT)
        except subprocess.TimeoutExpired:
            raise HandshakeError(f"the server did not exit within {EXIT_TIMEOUT} s of its input closing") from None

    def stop(self):
        if self.process.poll() is None:
            self.process.kill()
            self.process.wait()
        self.reader.join(5)
        for pipe in (self.process.stdin, self.process.stdout):
            try:
                pipe.close()
            except OSError:
                pass


def handshake(command: list[str], dump: str | None, log=print) -> None:
    server = Server(command)
    try:
        initialized = server.request("initialize", {
            "protocolVersion": PROTOCOL_VERSION,
            "capabilities": {},
            "clientInfo": {"name": "dumpminer-handshake", "version": "1.0.0"},
        })
        fail_on(check_initialize(initialized))
        info = initialized["serverInfo"]
        log(f"initialize: {info['name']} {info.get('version', '')}, protocol {initialized['protocolVersion']}")
        server.notify("notifications/initialized")

        tools = server.request("tools/list", {}).get("tools", [])
        fail_on(check_tools(tools))
        log(f"tools/list: {len(tools)} tools")

        catalog = server.call("list_rules", {})
        fail_on(check_rules(catalog))
        log(f"list_rules: {len(catalog['rules'])} rules, schema {catalog['schemaVersion']}")

        if dump is not None:
            handle = server.call("open_dump", {"path": os.path.abspath(dump)})["handle"]
            log(f"open_dump: {handle}")
            analysis = server.call("analyze_dump", {"handle": handle}, ANALYSIS_TIMEOUT)
            verdict = analysis.get("verdict") or {}
            if not verdict.get("kind") or not analysis.get("rules"):
                raise HandshakeError("analyze_dump returned no verdict or no rules")
            log(f"analyze_dump: {analysis['status']}, {verdict['kind']}: {verdict.get('text', '')}")
            server.call("close_dump", {"handle": handle})
            log("close_dump: closed")

        code = server.close()
        if code != 0:
            raise HandshakeError(f"the server exited with {code} once its input closed")
        log("The server exited with 0 once its input closed.")
    finally:
        server.stop()


def fail_on(problems: list[str]):
    if problems:
        raise HandshakeError("; ".join(problems))


def main(arguments: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Checks that a built dumpminer serves MCP as a client starts it.")
    parser.add_argument("--dump", help="a dump to open and analyse")
    parser.add_argument("command", nargs=argparse.REMAINDER, help="what starts dumpminer")
    options = parser.parse_args(arguments)
    if not options.command:
        parser.error("the command that starts dumpminer is missing")
    # The full path, with its extension: Windows starts a batch file, as dnx and an installed tool are, only by that.
    executable = shutil.which(options.command[0])
    if executable is None:
        print(f"error: {options.command[0]} was not found", file=sys.stderr)
        return 1
    try:
        handshake([executable, *options.command[1:], "mcp", "--offline"], options.dump)
    except (HandshakeError, OSError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
