"""Runs the real MCP server process against a stand-in for the game. python -m unittest discover tools/bridge"""
import json
import os
import re
import socketserver
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import oni_mcp  # noqa: E402


class FakeGameServer(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True

    def __init__(self, token="secret", drop_after=None, delay=0.0):
        self.token = token
        self.drop_after = drop_after
        self.delay = delay
        self.connections = 0
        self.requests = 0
        self._lock = threading.Lock()
        super().__init__(("127.0.0.1", 0), FakeGameHandler)
        self._thread = threading.Thread(target=self.serve_forever, daemon=True)
        self._thread.start()

    def stop(self):
        self.shutdown()
        self.server_close()


class FakeGameHandler(socketserver.StreamRequestHandler):
    def handle(self):
        srv = self.server
        with srv._lock:
            srv.connections += 1
        handled = 0
        try:
            for line in self.rfile:
                request = json.loads(line)
                with srv._lock:
                    srv.requests += 1
                handled += 1
                if srv.delay:
                    time.sleep(srv.delay)
                if request.get("token") != srv.token:
                    reply = {"ok": False, "error": "Wrong token."}
                    self.wfile.write(json.dumps(reply).encode() + b"\n")
                    return
                method = request.get("method")
                args = request.get("args", {})
                if method == "batch":
                    reply = {"ok": True, "result": [self.answer(c["method"], c["args"]) for c in args["calls"]]}
                else:
                    reply = self.answer(method, args)
                self.wfile.write(json.dumps(reply).encode() + b"\n")
                if srv.drop_after is not None and handled >= srv.drop_after:
                    return
        except OSError:
            return

    def answer(self, method, args):
        if method == "wait":
            time.sleep(args["timeout"])
            return {"ok": True, "result": {"method": "wait"}}
        if method == "geysers":
            reply = {"ok": False, "error": "No colony is loaded."}
        elif method == "explode":
            reply = {"ok": False, "error": "Unknown method 'explode'."}
        elif method == "table":
            reply = {
                "ok": True,
                "result": [
                    {"id": 1, "name": "Alpha", "temp": 20.0, "ok": True},
                    {"id": 2, "name": "Be|ta", "temp": -5.5, "ok": False, "extra": "new_field"},
                ],
            }
        else:
            reply = {
                "ok": True,
                "result": {"method": method, "args": args, "name": "Zażółć", "count": 3.0},
            }
        return reply


class McpTest(unittest.TestCase):
    def setUp(self):
        self.game = FakeGameServer(token="secret")
        self.addCleanup(self.game.stop)
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.session = Path(folder.name) / "session.json"
        self.write_session(self.game.server_address[1], "secret")

    def write_session(self, port, token):
        self.session.write_text(json.dumps({"port": port, "token": token, "pid": 1}), encoding="utf-8")

    def env(self):
        return {**os.environ, "BRUTAL_ONI_BRIDGE_FILE": str(self.session)}

    def run_server(self, *messages, argv=()):
        data = b"".join(json.dumps(m).encode() + b"\n" for m in messages)
        return subprocess.run(
            [sys.executable, str(HERE / "oni_mcp.py"), *argv],
            input=data,
            capture_output=True,
            timeout=30,
            env=self.env(),
        )

    def tool(self, name, **arguments):
        done = self.run_server(
            {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": name, "arguments": arguments}}
        )
        self.assertEqual(done.stderr, b"")
        result = json.loads(done.stdout)["result"]
        return result["isError"], result["content"][0]["text"]

    def test_handshake_and_compact_tool_list(self):
        done = self.run_server(
            {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-03-26"}},
            {"jsonrpc": "2.0", "method": "notifications/initialized"},
            {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
            {"jsonrpc": "2.0", "id": 3, "method": "nonsense"},
        )
        replies = [json.loads(line) for line in done.stdout.splitlines()]
        self.assertEqual([r["id"] for r in replies], [1, 2, 3])
        self.assertEqual(replies[0]["result"]["protocolVersion"], "2025-03-26")
        tool_list = replies[1]["result"]["tools"]
        self.assertEqual([t["name"] for t in tool_list], ["oni_read", "oni_batch"])
        # Every documented read is discoverable in oni_read's description.
        desc = tool_list[0]["description"]
        for name in oni_mcp.READS:
            self.assertIn(f"- {name}:", desc)
        # Compact tool list is well under the original 8,931 chars.
        self.assertLess(len(oni_mcp.compact(replies[1]["result"])), 3600)
        self.assertEqual(replies[2]["error"]["code"], -32601)

    def test_call_passes_unknown_reads_and_params_through(self):
        failed, text = self.tool("oni_read", read="future_read", args={"x": 3, "world": "Ceres", "new_opt": True})
        self.assertFalse(failed)
        self.assertIn("method: future_read", text)
        self.assertIn("new_opt:true", text)
        self.assertIn("name: Zażółć", text)
        self.assertIn("count: 3", text)
        self.assertNotIn("3.0", text)

        # Also works if arguments are passed at top level alongside 'read'.
        failed2, text2 = self.tool("oni_read", read="area", x=7, world="Ceres")
        self.assertFalse(failed2)
        self.assertIn("x:7", text2)

    def test_text_encoding_tables_and_escaping(self):
        failed, text = self.tool("oni_read", read="table")
        self.assertFalse(failed)
        lines = text.splitlines()
        self.assertEqual(lines[0], "id|name|temp|ok|extra")
        self.assertEqual(lines[1], "1|Alpha|20|true|")
        self.assertEqual(lines[2], '2|"Be|ta"|-5.5|false|new_field')

    def test_rows_with_nested_cells_stay_on_one_line(self):
        table = {"cols": ["id", "gen", "queue"], "rows": [[1, {"Coal": 2}, None], [2, None, ["a|b", "c"]]]}
        self.assertEqual(oni_mcp.encode_text(table), 'cols: [id,gen,queue]\nrows:\n 1|{Coal:2}|null\n 2|null|["a|b",c]')

    def test_connection_reused_across_calls(self):
        done = self.run_server(
            {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": "oni_read", "arguments": {"read": "status"}}},
            {"jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": {"name": "oni_read", "arguments": {"read": "worlds"}}},
            {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "oni_batch", "arguments": {"calls": [{"read": "dupes"}, {"read": "power"}]}}},
        )
        self.assertEqual(done.stderr, b"")
        replies = [json.loads(line) for line in done.stdout.splitlines()]
        self.assertEqual(len(replies), 3)
        self.assertTrue(all(not r["result"]["isError"] for r in replies))
        self.assertEqual(self.game.connections, 1)
        self.assertEqual(self.game.requests, 3)

    def test_recovers_after_game_restart_with_new_port_and_token(self):
        proc = subprocess.Popen(
            [sys.executable, str(HERE / "oni_mcp.py")],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            env=self.env(),
        )
        self.addCleanup(proc.kill)

        def send(msg):
            proc.stdin.write(json.dumps(msg).encode() + b"\n")
            proc.stdin.flush()
            return json.loads(proc.stdout.readline())

        r1 = send({"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": "oni_read", "arguments": {"read": "status"}}})
        self.assertFalse(r1["result"]["isError"])

        # Restart the game on a new port and new token.
        self.game.stop()
        game2 = FakeGameServer(token="new-secret-2")
        self.addCleanup(game2.stop)
        self.write_session(game2.server_address[1], "new-secret-2")

        r2 = send({"jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": {"name": "oni_read", "arguments": {"read": "worlds"}}})
        self.assertFalse(r2["result"]["isError"])
        self.assertIn("method: worlds", r2["result"]["content"][0]["text"])
        self.assertEqual(game2.connections, 1)

        proc.stdin.close()
        stderr = proc.stderr.read()
        proc.stdout.close()
        proc.stderr.close()
        proc.wait(timeout=5)
        self.assertEqual(stderr, b"")

    def test_recovers_after_stale_socket_close(self):
        self.game.stop()
        flaky = FakeGameServer(token="secret", drop_after=1)
        self.addCleanup(flaky.stop)
        self.write_session(flaky.server_address[1], "secret")

        done = self.run_server(
            {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": "oni_read", "arguments": {"read": "status"}}},
            {"jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": {"name": "oni_read", "arguments": {"read": "worlds"}}},
        )
        replies = [json.loads(line) for line in done.stdout.splitlines()]
        self.assertFalse(replies[0]["result"]["isError"])
        self.assertFalse(replies[1]["result"]["isError"])
        self.assertEqual(flaky.connections, 2)

    def test_batch_partial_and_total_failure(self):
        failed, text = self.tool(
            "oni_batch",
            calls=[
                {"read": "worlds"},
                {"read": "geysers"},
                {"read": "explode"},
                {"read": "power", "args": {"world": 2}},
            ],
        )
        self.assertFalse(failed)
        self.assertTrue(text.startswith("2/4 failed: geysers, explode"))
        self.assertIn("=== worlds ===", text)
        self.assertIn("=== geysers [ERROR] ===\nNo colony is loaded.", text)
        self.assertIn("=== explode [ERROR] ===\nUnknown method 'explode'.", text)
        self.assertIn("=== power {world:2} ===", text)

        # When every call in a batch fails, isError is True.
        all_failed, text_all = self.tool("oni_batch", calls=[{"read": "geysers"}, {"read": "explode"}])
        self.assertTrue(all_failed)
        self.assertIn("2/2 failed: geysers, explode", text_all)

    def test_a_wait_does_not_hold_up_other_reads(self):
        proc = subprocess.Popen([sys.executable, str(HERE / "oni_mcp.py")], stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=self.env())
        self.addCleanup(proc.stdout.close)
        self.addCleanup(proc.stdin.close)
        self.addCleanup(proc.kill)
        for number, arguments in ((1, {"read": "wait", "args": {"timeout": 1.5}}), (2, {"read": "worlds"})):
            message = {"jsonrpc": "2.0", "id": number, "method": "tools/call", "params": {"name": "oni_read", "arguments": arguments}}
            proc.stdin.write(json.dumps(message).encode() + b"\n")
        proc.stdin.flush()
        self.assertEqual([json.loads(proc.stdout.readline())["id"] for _ in range(2)], [2, 1])

    def test_malformed_messages_do_not_end_the_server(self):
        call = {"jsonrpc": "2.0", "id": 1, "method": "tools/call"}
        done = self.run_server(
            [1],
            {**call, "params": ["x"]},
            {**call, "params": {"name": "oni_read", "arguments": ["x"]}},
            {**call, "params": {"name": "oni_read", "arguments": {"read": "worlds"}}},
        )
        replies = [json.loads(line) for line in done.stdout.splitlines()]
        self.assertEqual([r["error"]["code"] if "error" in r else r["result"]["isError"] for r in replies], [-32600, -32600, True, False])

    def test_a_frozen_game_is_not_asked_twice(self):
        with patch.dict(os.environ, self.env()), oni_mcp.BridgeClient(read_timeout=5) as client:
            client.read("status", {})
            client.read_timeout, self.game.delay = 0.2, 1.0
            with self.assertRaises(oni_mcp.BridgeTimeout):
                client.read("worlds", {})
        self.assertEqual(self.game.connections, 1)

    def test_errors_are_short_and_clear(self):
        self.write_session(self.game.server_address[1], "old")
        self.assertEqual(self.tool("oni_read", read="worlds"), (True, "Wrong token."))

        self.game.stop()
        failed, msg = self.tool("oni_read", read="worlds")
        self.assertTrue(failed)
        self.assertIn("not running", msg.lower())

        self.session.write_text("{partial", encoding="utf-8")
        failed, msg = self.tool("oni_read", read="worlds")
        self.assertTrue(failed)
        self.assertIn("incomplete", msg.lower())

        self.session.unlink()
        failed, msg = self.tool("oni_read", read="worlds")
        self.assertTrue(failed)
        self.assertIn("no session file", msg.lower())

    def test_timeout_error_and_recovery(self):
        self.game.stop()
        slow = FakeGameServer(token="secret", delay=0.4)
        self.addCleanup(slow.stop)
        self.write_session(slow.server_address[1], "secret")

        old_env = os.environ.get("BRUTAL_ONI_BRIDGE_FILE")
        os.environ["BRUTAL_ONI_BRIDGE_FILE"] = str(self.session)
        try:
            with oni_mcp.BridgeClient(connect_timeout=1.0, read_timeout=0.1) as client:
                with self.assertRaises(oni_mcp.BridgeConnectionError) as ctx:
                    client.read("status", {})
                self.assertIn("timed out", str(ctx.exception).lower())
                # Socket was closed on timeout; once game finishes loading, next call works cleanly.
                slow.delay = 0.0
                client.read_timeout = 5.0
                res = client.read("worlds", {})
                self.assertEqual(res["method"], "worlds")
        finally:
            if old_env is None:
                os.environ.pop("BRUTAL_ONI_BRIDGE_FILE", None)
            else:
                os.environ["BRUTAL_ONI_BRIDGE_FILE"] = old_env

    def test_command_line(self):
        done = self.run_server(argv=("call", "power", '{"world": 1}'))
        self.assertEqual((done.returncode, json.loads(done.stdout)["args"]), (0, {"world": 1}))

        done_batch = self.run_server(argv=("call", "batch", '[{"read": "worlds"}, {"read": "geysers"}]'))
        self.assertEqual(done_batch.returncode, 0)
        parsed = json.loads(done_batch.stdout)
        self.assertEqual([("result" in a, "error" in a) for a in parsed], [(True, False), (False, True)])

        self.assertEqual(self.run_server(argv=("call", "geysers")).returncode, 1)
        self.assertEqual(self.run_server(argv=("call", "power", "{bad")).returncode, 2)

    def test_tools_match_the_mod(self):
        source = (HERE.parents[1] / "src/BrutalOni.Bridge/Reads.cs").read_text(encoding="utf-8")
        methods = set(re.findall(r'^\s+\["(\w+)"\] = \w+,$', source, re.M))
        self.assertEqual(methods | {"status", "log", "wait"}, set(oni_mcp.READS))


if __name__ == "__main__":
    unittest.main()
