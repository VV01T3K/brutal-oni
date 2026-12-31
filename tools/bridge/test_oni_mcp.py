"""Runs the real MCP server process against a stand-in for the game. python -m unittest discover tools/bridge"""
import json
import math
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
import oni_notes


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
        elif method == "area" and args.get("width") == 999:
            reply = {"ok": False, "error": "'width' must be from 32 to 64."}
        elif method == "huge":
            reply = {
                "ok": True,
                "result": {
                    "received_args": args,
                    "lines": [f"row-{i:04d} " + ("x" * 90) for i in range(200)],
                },
            }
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
        # Compact tool list is well under round 1's 3,044 chars.
        self.assertLess(len(oni_mcp.compact(replies[1]["result"])), 3800)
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
        self.assertEqual(lines[1], "1|Alpha|20|true")
        self.assertEqual(lines[2], '2|"Be|ta"|-5.5|false|new_field')

    def test_rows_with_nested_cells_stay_on_one_line(self):
        table = {"cols": ["id", "gen", "queue"], "rows": [[1, {"Coal": 2}, None], [2, None, ["a|b", "c"]]]}
        self.assertEqual(oni_mcp.encode_text(table), 'id|gen|queue\n1|{Coal:2}\n2||["a|b",c]')

    def test_flood_guard_truncates_and_full_bypasses(self):
        failed, text = self.tool("oni_read", read="huge", args={"world": 0})
        self.assertFalse(failed)
        self.assertLessEqual(len(text), oni_mcp.MAX_CHARS)
        self.assertIn("[truncated:", text)
        self.assertIn("full:true", text)
        self.assertIn("received_args: {world:0}", text)

        # Passing full:true returns everything and does not forward 'full' to the mod.
        failed_full, full_text = self.tool("oni_read", read="huge", args={"world": 0, "full": True})
        self.assertFalse(failed_full)
        self.assertNotIn("[truncated:", full_text)
        self.assertGreater(len(full_text), oni_mcp.MAX_CHARS)
        self.assertIn("received_args: {world:0}", full_text)
        self.assertIn("row-0199", full_text)

        # In a batch, an oversized read is truncated without losing sibling reads.
        failed_b, batch_text = self.tool("oni_batch", calls=[{"read": "huge"}, {"read": "worlds"}])
        self.assertFalse(failed_b)
        self.assertIn("[truncated:", batch_text)
        self.assertIn("=== worlds ===\nmethod: worlds", batch_text)

    def test_argument_errors_include_usage_help(self):
        failed, text = self.tool("oni_read", read="area", args={"width": 999})
        self.assertTrue(failed)
        self.assertIn("'width' must be from 32 to 64.", text)
        self.assertIn("Usage: area(", text)
        self.assertIn("up to 64", text)

        # Batch per-call argument errors also include usage help; 'No colony is loaded.' does not.
        failed_b, batch_text = self.tool(
            "oni_batch",
            calls=[{"read": "area", "args": {"width": 999}}, {"read": "geysers"}],
        )
        self.assertTrue(failed_b)
        self.assertIn("Usage: area(", batch_text)
        self.assertNotIn("Usage: geysers(", batch_text)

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

    def test_part_answers_and_bad_batch_items_do_not_end_the_server(self):
        class Client:
            def read(self, method, params=None):
                return {"mask_z": "x"}

            def batch(self, calls, **_):
                return [{"read": c.get("read"), "result": {}} for c in calls]

        def ask(name, arguments, client):
            message = {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": name, "arguments": arguments}}
            return oni_mcp.handle(message, client)["result"]

        self.assertFalse(ask("oni_read", {"read": "layer", "args": {"layer": "temperature", "fields": "mask_z"}}, Client())["isError"])
        self.assertTrue(ask("oni_batch", {"calls": [{"read": 123}]}, Client())["isError"])
        broken = ask("oni_read", {"read": "layer"}, Client())  # Not a whole layer answer: a bug on either side.
        self.assertTrue(broken["isError"])
        self.assertIn("KeyError", broken["content"][0]["text"])

    def test_half_a_surrogate_pair_can_be_sent(self):
        for reply in ({"id": "\ud800", "result": {}}, {"id": 1, "result": "Złoto"}):
            self.assertEqual(json.loads(oni_mcp.encoded(reply)), reply)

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
        self.assertEqual(methods | {"status", "log", "wait", "change"} | set(oni_notes.LOCAL_READS), set(oni_mcp.READS))


# ---- Lossless decoder for encode_text (verifies every shape can be rebuilt without outside knowledge) ----

_JSON_DECODER = json.JSONDecoder()
_INT_RE = re.compile(r"^-?(?:0|[1-9]\d*)$")
_FLOAT_RE = re.compile(r"^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$")
_REF_LINE_RE = re.compile(r"^(\$[1-9]\d*) = (.*)$")


def _parse_inline(text, pos=0, stop="", refs=None):
    n = len(text)
    if pos >= n:
        return "", pos
    ch = text[pos]
    if ch == '"':
        val, end = _JSON_DECODER.raw_decode(text, pos)
        return val, end
    if ch == "[":
        pos += 1
        items = []
        if pos < n and text[pos] == "]":
            return items, pos + 1
        while pos < n:
            val, pos = _parse_inline(text, pos, stop=",]", refs=refs)
            items.append(val)
            if pos < n and text[pos] == ",":
                pos += 1
            elif pos < n and text[pos] == "]":
                return items, pos + 1
            else:
                raise ValueError(f"Expected ',' or ']' at {pos} in {text!r}")
        raise ValueError(f"Unterminated '[' in {text!r}")
    if ch == "{":
        pos += 1
        obj = {}
        if pos < n and text[pos] == "}":
            return obj, pos + 1
        while pos < n:
            key, pos = _parse_key(text, pos, stop=":")
            if pos >= n or text[pos] != ":":
                raise ValueError(f"Expected ':' at {pos} in {text!r}")
            pos += 1
            val, pos = _parse_inline(text, pos, stop=",}", refs=refs)
            obj[key] = val
            if pos < n and text[pos] == ",":
                pos += 1
            elif pos < n and text[pos] == "}":
                return obj, pos + 1
            else:
                raise ValueError(f"Expected ',' or '}}' at {pos} in {text!r}")
        raise ValueError(f"Unterminated '{{' in {text!r}")
    end = pos
    while end < n and text[end] not in stop:
        end += 1
    token = text[pos:end]
    return _parse_scalar_token(token, refs=refs), end


def _parse_key(text, pos, stop=":"):
    if pos < len(text) and text[pos] == '"':
        val, end = _JSON_DECODER.raw_decode(text, pos)
        return val, end
    end = pos
    while end < len(text) and text[end] not in stop:
        end += 1
    return text[pos:end], end


def _parse_scalar_token(token, refs=None):
    if refs and token in refs:
        return refs[token]
    if token == "null":
        return None
    if token == "true":
        return True
    if token == "false":
        return False
    if _INT_RE.match(token):
        return int(token)
    if _FLOAT_RE.match(token):
        return float(token)
    return token


def _split_top_level(line, sep="|"):
    parts = []
    pos = 0
    n = len(line)
    depth = 0
    start = 0
    while pos < n:
        ch = line[pos]
        if ch == '"' and pos == start or (ch == '"' and pos > 0 and line[pos - 1] in (sep, "[", "{", ",", ":")):
            _, pos = _JSON_DECODER.raw_decode(line, pos)
            continue
        if ch in "[{":
            depth += 1
        elif ch in "]}":
            depth = max(0, depth - 1)
        elif ch == sep and depth == 0:
            parts.append(line[start:pos])
            start = pos + 1
        pos += 1
    parts.append(line[start:])
    return parts


def _split_key_line(content):
    """If content is 'key: val' or 'key:', return (key, rest_or_None). Else None."""
    if not content:
        return None
    if content[0] == '"':
        try:
            key, end = _JSON_DECODER.raw_decode(content, 0)
        except json.JSONDecodeError:
            return None
        if end < len(content) and content[end] == ":":
            rest = content[end + 1:]
            if rest == "":
                return key, None
            if rest.startswith(" "):
                return key, rest[1:]
        return None
    if content[0] in ("-", "[", "{", "$"):
        return None
    # Unquoted key cannot contain '|' or ':'
    idx = content.find(":")
    if idx <= 0:
        return None
    key = content[:idx]
    if "|" in key:
        return None
    rest = content[idx + 1:]
    if rest == "":
        return key, None
    if rest.startswith(" "):
        return key, rest[1:]
    return None


def _has_unquoted_pipe(content):
    return len(_split_top_level(content, "|")) > 1


def _parse_all_line(content, refs):
    # content is after "all: "
    result = {}
    pos = 0
    n = len(content)
    while pos < n:
        key, pos = _parse_key(content, pos, stop="=")
        if pos >= n or content[pos] != "=":
            raise ValueError(f"Expected '=' in all line: {content!r}")
        pos += 1
        val, pos = _parse_inline(content, pos, stop=",", refs=refs)
        result[key] = val
        if pos < n and content[pos] == ",":
            pos += 1
            if pos < n and content[pos] == " ":
                pos += 1
    return result


def _parse_table(lines, idx, indent, is_dict_embedded=False):
    refs = {}
    const_cols = {}
    while idx < len(lines):
        line = lines[idx]
        if _line_indent(line) != indent:
            break
        content = line[indent:]
        m = _REF_LINE_RE.match(content)
        if m:
            val, _ = _parse_inline(m.group(2), 0, stop="")
            refs[m.group(1)] = val
            idx += 1
            continue
        if content.startswith("all: "):
            const_cols = _parse_all_line(content[5:], refs)
            idx += 1
            continue
        break
    header_line = lines[idx][indent:]
    active_cols = [_parse_key(part, 0, stop="")[0] for part in _split_top_level(header_line, "|")]
    idx += 1
    rows = []
    while idx < len(lines):
        line = lines[idx]
        if _line_indent(line) != indent:
            break
        content = line[indent:]
        if is_dict_embedded and not _has_unquoted_pipe(content) and _split_key_line(content) is not None:
            break
        if content == "|":
            raw_cells = []
        else:
            raw_cells = _split_top_level(content, "|")
            if len(raw_cells) == 2 and raw_cells[1] == "" and len(active_cols) >= 2:
                # Could be a 1-cell row with trailing '|' guard or a 2-cell row with empty 2nd cell; both pad identically.
                raw_cells = raw_cells[:1]
        row = dict(const_cols)
        for ci, cell in enumerate(raw_cells):
            if cell != "":
                val, end = _parse_inline(cell, 0, stop="", refs=refs)
                if end != len(cell):
                    raise ValueError(f"Trailing text in cell {cell!r}")
                row[active_cols[ci]] = val
        rows.append(row)
        idx += 1
    all_cols = list(active_cols) + [k for k in const_cols if k not in active_cols]
    return all_cols, rows, idx


def _line_indent(line):
    return len(line) - len(line.lstrip(" "))


def _is_table_start(lines, idx, indent):
    cur = idx
    while cur < len(lines) and _line_indent(lines[cur]) == indent:
        content = lines[cur][indent:]
        if _REF_LINE_RE.match(content) or content.startswith("all: "):
            cur += 1
            continue
        return _has_unquoted_pipe(content) and _split_key_line(content) is None
    return False


def _decode_block(lines, idx, indent):
    content = lines[idx][indent:]
    # 1. Bullet list (- item)
    if content.startswith("- "):
        items = []
        while idx < len(lines) and _line_indent(lines[idx]) == indent and lines[idx][indent:].startswith("- "):
            first = lines[idx][indent + 2:]
            sub_lines = [" " * (indent + 1) + first]
            idx += 1
            while idx < len(lines) and _line_indent(lines[idx]) >= indent + 1:
                sub_lines.append(lines[idx])
                idx += 1
            if len(sub_lines) == 1 and _split_key_line(first) is None and not first.startswith("- "):
                val, end = _parse_inline(first, 0, stop="")
                if end != len(first):
                    raise ValueError(f"Trailing text in list item {first!r}")
                items.append(val)
            else:
                val, _ = _decode_block(sub_lines, 0, indent + 1)
                items.append(val)
        return items, idx

    # 2. Standalone table (no dict keys before it)
    if _is_table_start(lines, idx, indent):
        cols, rows, next_idx = _parse_table(lines, idx, indent, is_dict_embedded=True)
        # If dict keys follow at the same indent, this was a dict with embedded {cols, rows}.
        if next_idx < len(lines) and _line_indent(lines[next_idx]) == indent and _split_key_line(lines[next_idx][indent:]) is not None:
            obj = {"cols": cols, "rows": [[r.get(c) for c in cols] for r in rows]}
            rest_obj, next_idx = _decode_dict(lines, next_idx, indent, obj)
            return rest_obj, next_idx
        return rows, next_idx

    # 3. Dict (key: val or key:)
    if _split_key_line(content) is not None:
        return _decode_dict(lines, idx, indent, {})

    # 4. Single scalar or multiline scalar list
    scalars = []
    while idx < len(lines) and _line_indent(lines[idx]) == indent:
        c = lines[idx][indent:]
        val, end = _parse_inline(c, 0, stop="")
        if end != len(c):
            raise ValueError(f"Trailing text in scalar {c!r}")
        scalars.append(val)
        idx += 1
    if len(scalars) == 1 and indent == 0:
        return scalars[0], idx
    return scalars, idx


def _decode_dict(lines, idx, indent, obj):
    while idx < len(lines) and _line_indent(lines[idx]) == indent:
        content = lines[idx][indent:]
        if _is_table_start(lines, idx, indent):
            cols, rows, idx = _parse_table(lines, idx, indent, is_dict_embedded=True)
            obj["cols"] = cols
            obj["rows"] = [[r.get(c) for c in cols] for r in rows]
            continue
        parsed = _split_key_line(content)
        if parsed is None:
            break
        key, rest = parsed
        idx += 1
        if rest is not None:
            val, end = _parse_inline(rest, 0, stop="")
            if end != len(rest):
                raise ValueError(f"Trailing text in dict value {rest!r}")
            obj[key] = val
        else:
            val, idx = _decode_block(lines, idx, indent + 1)
            obj[key] = val
    return obj, idx


def decode_text(text):
    lines = text.splitlines()
    if not lines:
        return ""
    val, idx = _decode_block(lines, 0, 0)
    if idx != len(lines):
        raise ValueError(f"Unconsumed lines starting at {idx}: {lines[idx]!r}")
    return val


def _canonicalize(value):
    """Canonical form for comparing JSON before/after encode_text: normalizes 3.0->3 and {cols,rows} tables."""
    if isinstance(value, float) and math.isfinite(value) and value == int(value):
        return int(value)
    if isinstance(value, list):
        return [_canonicalize(v) for v in value]
    if isinstance(value, dict):
        if oni_mcp._is_colrow_dict(value):
            cols = value["cols"]
            norm_rows = []
            for r in value["rows"]:
                rec = {}
                for i, c in enumerate(cols):
                    v = r[i] if i < len(r) else None
                    if v is not None:
                        rec[c] = _canonicalize(v)
                norm_rows.append(rec)
            if set(value.keys()) == {"cols", "rows"}:
                return norm_rows
            out = {}
            for k, v in value.items():
                if k not in ("cols", "rows"):
                    out[k] = _canonicalize(v)
            out["__table__"] = norm_rows
            return out
        return {k: _canonicalize(v) for k, v in value.items()}
    return value


class EncodingRoundTripTest(unittest.TestCase):
    def assertRoundTrip(self, value, msg=None):
        encoded = oni_mcp.encode_text(value)
        decoded = decode_text(encoded)
        self.assertEqual(_canonicalize(decoded), _canonicalize(value), msg=f"{msg or ''}\n--- encoded ---\n{encoded}")

    def test_scalars_and_awkward_strings(self):
        cases = [
            None,
            True,
            False,
            0,
            -42,
            3.0,
            -5.5,
            "",
            " ",
            " leading",
            "trailing ",
            "true",
            "false",
            "null",
            "0",
            "42",
            "-5.5",
            "1e5",
            "+3",
            ".5",
            "007",
            "$1",
            "$12",
            "$foo",
            "[not a list]",
            "{not:a dict}",
            '"quoted"',
            'mid"quote',
            "back\\slash",
            "a|b",
            "a,b",
            "a: b",
            "a=b",
            "line1\nline2",
            "cr\r\nlf",
            "- dash",
            "all: x=1",
            "Zażółć gęślą jaźń • 100 ºC",
        ]
        for s in cases:
            with self.subTest(value=s):
                self.assertRoundTrip(s)
                self.assertRoundTrip({"k": s})
                self.assertRoundTrip([s, "plain"])
                self.assertRoundTrip([{"a": s, "b": 1}, {"a": "ok", "b": 2}])

    def test_awkward_dict_keys_and_small_nested_objects(self):
        data = {
            "": "empty key",
            "a:b": "colon key",
            "a|b": "pipe key",
            " spaced ": "padded",
            "line\nbreak": "newline key",
            "small_dict": {"x": 1, "y": "a,b}c", "nested": [1, "2", None]},
            "small_list": [{"what": "Crops", "detail": "a, b"}],
            "empty_list": [],
            "empty_dict": {},
            "single_long_scalar_list": ["x" * 120],
            "multiline_awkward_scalars": ["a" * 60, "b: c", "d|e", "- item", "123", "true", "line\n2", "$1"],
            "list_of_lists": [["RefinedMetal", 800], ["BuildingGasket", 4]],
        }
        self.assertRoundTrip(data)

    def test_tables_constant_cols_repeats_and_trailing_empties(self):
        long_status = "Power Available: 40.0 kJ / 40.0 kJ; Heat Production: 1.25 kDTU/s"
        long_status_2 = "No Automation Wire Connected; Power Available: 16.7 kJ / 20.0 kJ"
        # List of objects with constant cols, repeated long strings, missing vs None, and trailing empties.
        obj_table = {
            "dupes": [
                {"name": "Hassan", "world": "Subzerito", "hp": 100, "status": long_status, "extra": None},
                {"name": "Banhi", "world": "Subzerito", "hp": 100, "status": long_status, "extra": None},
                {"name": "Mae", "world": "Subzerito", "hp": 100, "status": long_status_2, "note": "a: b"},
                {"name": "Otto", "world": "Subzerito", "hp": 100, "status": long_status_2},
            ],
            "rev": "abc-1",
        }
        encoded = oni_mcp.encode_text(obj_table)
        self.assertIn("all: world=Subzerito, hp=100", encoded)
        self.assertIn("$1 = " + long_status, encoded)
        self.assertRoundTrip(obj_table)

        # True vs 1 must NOT be collapsed into a constant column.
        bool_vs_int = [{"a": True, "b": 1}, {"a": 1, "b": 2}]
        self.assertNotIn("all:", oni_mcp.encode_text(bool_vs_int))
        self.assertRoundTrip(bool_vs_int)

        # {cols, rows} with sibling keys, constant null cols, ragged rows, repeated dicts, and key named "all".
        colrow = {
            "matching": 10,
            "all": "literal_all_key",
            "cols": ["id", "prefab", "w", "rot", "pri", "gen", "status"],
            "rows": [
                [1, "Battery", 0, None, None, {"Coal": 2, "Hydrogen": 4, "Steam": 1}, long_status],
                [2, "Battery", 0, None, None, {"Coal": 2, "Hydrogen": 4, "Steam": 1}, long_status],
                [3, "Wire", 0],
                [None, None, 0],
                *([i, "Battery", 0, None, None, None, long_status] for i in range(4, 10)),
            ],
            "rev": "xyz-9",
        }
        enc_cr = oni_mcp.encode_text(colrow)
        self.assertIn('"all": literal_all_key', enc_cr)
        self.assertIn("all: w=0, rot=null, pri=null", enc_cr)
        self.assertRoundTrip(colrow)

        # Table with a 1-cell row containing ': ' followed by sibling dict key.
        one_cell_colon = {
            "cols": ["label", "note"],
            "rows": [["foo: bar", None], ["baz", "ok"]],
            "rev": "r-1",
        }
        self.assertRoundTrip(one_cell_colon)

    def test_round2_samples_if_present(self):
        sample_dir = Path(tempfile.gettempdir()) / "oni-bridge-work" / "round2"
        if not sample_dir.is_dir():
            return
        for path in sorted(sample_dir.glob("*.json")):
            with self.subTest(file=path.name):
                data = json.loads(path.read_text(encoding="utf-8"))
                self.assertRoundTrip(data, msg=path.name)


if __name__ == "__main__":
    unittest.main()
