"""MCP stdio bridge to the GameHelper Inspector plugin.

Claude Code <-stdio (MCP JSON-RPC)-> this script <-named pipe-> Inspector plugin inside GameHelper.
The pipe only accepts the Windows user that runs the overlay (not the game's user). Read-only.
No dependencies: the MCP protocol is handled by hand.

Manual test without MCP:  python inspector_mcp.py --call status
                          python inspector_mcp.py --call ui_find_text '{"query": "Warding Rune"}'
"""
import json
import os
import sys
import time

PIPE = "\\\\.\\pipe\\" + os.environ.get("GH_INSPECTOR_PIPE", "GameHelperInspector")
PROTOCOL = "2025-06-18"

ROOT = {
    "root": {"type": "string", "description": "UI root: hex address, or 'gameui' (default)"},
    "path": {"type": "array", "items": {"type": "integer"}, "description": "child indexes from root, e.g. [114,20,6]"},
}
TOOLS = [
    ("status", "Overlay/game status: game state, area (name, level, town/hideout), player, GameUi address, mouse position. Call first.", {}),
    ("ui_find_text", "Search the game UI tree for elements whose label text or string id contains `query` (case-insensitive). Returns each match's index path from GameUi, address, screen rect [x,y,w,h], text. Use it to find where a window's content lives.",
     {"query": {"type": "string"}, **ROOT, "visible_only": {"type": "boolean", "default": True}, "max_results": {"type": "integer", "default": 50}}),
    ("ui_tree", "Dump a UI subtree: per node path, addr, visible, children count, rect, string id, label text. Hidden children are counted but skipped when visible_only.",
     {**ROOT, "depth": {"type": "integer", "default": 2}, "visible_only": {"type": "boolean", "default": True}, "max_nodes": {"type": "integer", "default": 500}}),
    ("ui_at", "UI elements whose rect contains a screen point (default: current mouse position), smallest first. Like the overlay's Element Finder.",
     {"x": {"type": "integer"}, "y": {"type": "integer"}, **ROOT, "max_results": {"type": "integer", "default": 15}}),
    ("dump", "Reflect any GameHelper object to JSON by dotted path from the static Core class, e.g. 'States.InGameStateObject.CurrentAreaInstance.Player', 'States.InGameStateObject.GameUi', 'GHSettings'. Use [n] to index lists, [key] for dictionaries.",
     {"path": {"type": "string"}, "depth": {"type": "integer", "default": 2}, "max_items": {"type": "integer", "default": 50}, "private": {"type": "boolean", "default": False, "description": "include non-public members"}}),
    ("entities", "List entities in the current area, nearest first: id, metadata path, type/subtype, state, grid position, distance from player.",
     {"contains": {"type": "string", "description": "metadata path substring"}, "radius": {"type": "integer", "description": "max grid distance, 0 = any"},
      "max_results": {"type": "integer", "default": 100}, "components": {"type": "boolean", "default": False}, "include_sleeping": {"type": "boolean", "default": False}}),
    ("entity", "One entity by id with its components dumped (component names without a GameHelper reader show only their address).",
     {"id": {"type": "integer"}, "component": {"type": "string", "description": "only this component"}, "depth": {"type": "integer", "default": 2},
      "max_items": {"type": "integer", "default": 50}, "private": {"type": "boolean", "default": False}}),
    ("loaded_files", "Game files loaded for the current area (preload list), filtered by substring.",
     {"contains": {"type": "string"}, "max_results": {"type": "integer", "default": 200}}),
    ("read_memory", "Hex dump of game memory (read-only): bytes, qwords, ascii per 16-byte row.",
     {"address": {"type": "string", "description": "hex, e.g. 0x1A2B3C"}, "length": {"type": "integer", "default": 256, "maximum": 4096}}),
]


def call_pipe(method, params, retries=20):
    req = json.dumps({"id": 1, "method": method, "params": params or {}}) + "\n"
    last = None
    for _ in range(retries):
        try:
            with open(PIPE, "r+b", buffering=0) as f:
                f.write(req.encode("utf-8"))
                buf = b""
                while not buf.endswith(b"\n"):
                    chunk = f.read(65536)
                    if not chunk:
                        break
                    buf += chunk
            resp = json.loads(buf.decode("utf-8"))
            if "error" in resp:
                raise RuntimeError(resp["error"])
            return resp.get("result")
        except OSError as e:
            # Not found: the plugin is re-creating the pipe between clients (or the overlay is not running).
            # Busy: another client is connected. Both are retried for ~2 s.
            last = e
            time.sleep(0.1)
    if isinstance(last, FileNotFoundError):
        raise RuntimeError("Inspector pipe not found: GameHelper is not running, or the Inspector plugin is disabled")
    raise RuntimeError(f"Inspector pipe busy: {last}")


def send(msg):
    sys.stdout.buffer.write((json.dumps(msg, ensure_ascii=False) + "\n").encode("utf-8"))
    sys.stdout.buffer.flush()


def handle(msg):
    method, mid = msg.get("method"), msg.get("id")
    if mid is None:
        return  # notification
    if method == "initialize":
        ver = (msg.get("params") or {}).get("protocolVersion", PROTOCOL)
        send({"jsonrpc": "2.0", "id": mid, "result": {
            "protocolVersion": ver, "capabilities": {"tools": {}},
            "serverInfo": {"name": "gamehelper-inspector", "version": "1.0.0"}}})
    elif method == "ping":
        send({"jsonrpc": "2.0", "id": mid, "result": {}})
    elif method == "tools/list":
        send({"jsonrpc": "2.0", "id": mid, "result": {"tools": [
            {"name": n, "description": d, "inputSchema": {"type": "object", "properties": props},
             "annotations": {"readOnlyHint": True}} for n, d, props in TOOLS]}})
    elif method == "tools/call":
        p = msg.get("params") or {}
        try:
            result = call_pipe(p.get("name"), p.get("arguments") or {})
            text, err = json.dumps(result, ensure_ascii=False, separators=(",", ":")), False
        except Exception as e:
            text, err = str(e), True
        send({"jsonrpc": "2.0", "id": mid, "result": {"content": [{"type": "text", "text": text}], "isError": err}})
    else:
        send({"jsonrpc": "2.0", "id": mid, "error": {"code": -32601, "message": f"unknown method {method}"}})


def main():
    if len(sys.argv) >= 3 and sys.argv[1] == "--call":
        params = json.loads(sys.argv[3]) if len(sys.argv) > 3 else {}
        # Write UTF-8 bytes directly: game text can contain characters the Windows console code page
        # (e.g. cp1252) cannot encode, which made print() fail with UnicodeEncodeError.
        out = json.dumps(call_pipe(sys.argv[2], params), ensure_ascii=False, indent=1) + "\n"
        sys.stdout.buffer.write(out.encode("utf-8"))
        sys.stdout.buffer.flush()
        return
    for line in sys.stdin.buffer:
        line = line.strip()
        if not line:
            continue
        try:
            handle(json.loads(line))
        except Exception as e:
            sys.stderr.write(f"inspector_mcp: {e}\n")


if __name__ == "__main__":
    main()
