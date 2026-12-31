"""Runs the real MCP server process against a stand-in for the game. python -m unittest discover tools/bridge"""
import json
import os
import re
import socketserver
import subprocess
import sys
import tempfile
import threading
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import oni_mcp  # noqa: E402


class FakeGame(socketserver.StreamRequestHandler):
    def handle(self):
        for line in self.rfile:
            request = json.loads(line)
            if request["token"] != "secret":
                reply = {"ok": False, "error": "Wrong token."}
            elif request["method"] == "geysers":
                reply = {"ok": False, "error": "No colony is loaded."}
            else:
                reply = {"ok": True, "result": {"method": request["method"], "args": request["args"], "name": "Zażółć"}}
            self.wfile.write(json.dumps(reply).encode() + b"\n")


class McpTest(unittest.TestCase):
    def setUp(self):
        self.game = socketserver.ThreadingTCPServer(("127.0.0.1", 0), FakeGame)
        self.game.daemon_threads = True
        threading.Thread(target=self.game.serve_forever, daemon=True).start()
        self.addCleanup(self.game.server_close)
        self.addCleanup(self.game.shutdown)
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.session = Path(folder.name) / "session.json"
        self.write_session("secret")

    def write_session(self, token):
        self.session.write_text(json.dumps({"port": self.game.server_address[1], "token": token, "pid": 1}), encoding="utf-8")

    def run_server(self, *messages, argv=()):
        data = b"".join(json.dumps(m).encode() + b"\n" for m in messages)
        return subprocess.run([sys.executable, str(HERE / "oni_mcp.py"), *argv], input=data, capture_output=True, timeout=30,
                              env={**os.environ, "BRUTAL_ONI_BRIDGE_FILE": str(self.session)})

    def tool(self, name, **arguments):
        done = self.run_server({"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": name, "arguments": arguments}})
        self.assertEqual(done.stderr, b"")
        result = json.loads(done.stdout)["result"]
        return result["isError"], result["content"][0]["text"]

    def test_handshake_and_tool_list(self):
        done = self.run_server(
            {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-03-26"}},
            {"jsonrpc": "2.0", "method": "notifications/initialized"},
            {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
            {"jsonrpc": "2.0", "id": 3, "method": "nonsense"})
        replies = [json.loads(line) for line in done.stdout.splitlines()]
        self.assertEqual([r["id"] for r in replies], [1, 2, 3])
        self.assertEqual(replies[0]["result"]["protocolVersion"], "2025-03-26")
        self.assertEqual(len(replies[1]["result"]["tools"]), len(oni_mcp.READS) + 1)
        self.assertEqual(replies[2]["error"]["code"], -32601)

    def test_call_passes_arguments_and_keeps_unicode(self):
        failed, text = self.tool("oni_area", x=3, world="Ceres")
        self.assertFalse(failed)
        self.assertEqual(json.loads(text), {"method": "area", "args": {"x": 3, "world": "Ceres"}, "name": "Zażółć"})

    def test_batch_reports_each_failure_separately(self):
        failed, text = self.tool("oni_batch", calls=[{"read": "worlds"}, {"read": "geysers"}, {"read": "explode"}, {"read": "power", "args": {"world": 2}}])
        self.assertFalse(failed)
        answers = json.loads(text)
        self.assertEqual([("result" in a, "error" in a) for a in answers], [(True, False), (False, True), (False, True), (True, False)])
        self.assertEqual(answers[3]["result"]["args"], {"world": 2})

    def test_errors_are_readable(self):
        self.write_session("old")
        self.assertEqual(self.tool("oni_worlds"), (True, "Wrong token."))
        self.game.shutdown()
        self.game.server_close()
        self.assertIn("not running", self.tool("oni_worlds")[1])
        self.session.unlink()
        self.assertIn("has not run", self.tool("oni_worlds")[1])

    def test_command_line(self):
        done = self.run_server(argv=("call", "power", '{"world": 1}'))
        self.assertEqual((done.returncode, json.loads(done.stdout)["args"]), (0, {"world": 1}))
        self.assertEqual(self.run_server(argv=("call", "geysers")).returncode, 1)

    def test_tools_match_the_mod(self):
        source = (HERE.parents[1] / "src/BrutalOni.Bridge/Reads.cs").read_text(encoding="utf-8")
        methods = set(re.findall(r'^\s+\["(\w+)"\] = \w+,$', source, re.M))
        self.assertEqual(methods | {"status", "log"}, set(oni_mcp.READS))


if __name__ == "__main__":
    unittest.main()
