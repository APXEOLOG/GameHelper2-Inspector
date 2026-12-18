# Inspector: notes for agents

User-facing install steps are in [README.md](README.md).

Read-only access to live GameHelper data for scripts and AI agents. The plugin answers JSON queries over a local named pipe; `mcp/inspector_mcp.py` exposes the same queries as MCP tools (for Claude Code and other MCP clients).

Typical uses: finding where a game window's content lives in the UI tree before writing a plugin feature, checking component values on entities, dumping any `Core.*` object, reading raw memory while recovering offsets.

```
MCP client --stdio--> mcp/inspector_mcp.py --named pipe--> Inspector plugin (inside GameHelper)
```

## Guarantees

- **Read-only.** It never sends input, clicks, or writes game memory. Queries only read what GameHelper already reads.
- **Current user only.** The pipe `\\.\pipe\GameHelperInspector` is created with `PipeOptions.CurrentUserOnly`, so only processes running as the same Windows user as GameHelper can connect. Keep it that way; don't switch to a TCP/HTTP port, which any local user could reach.
- **Frame-consistent.** Requests are queued and answered on the render thread from `DrawUI`, within a per-frame budget (default 8 ms). If the plugin is disabled or rendering is toggled off, requests time out after 15 s with an explanatory error.

## Setup

1. Install the plugin (release zip or source build, see [README.md](README.md)) and enable **Inspector** in the overlay's plugin list. Its settings tab shows the pipe name, whether a client is connected, and the number of requests served.
2. Register the bridge with your MCP client. It needs only Python 3, no packages. The bridge ships next to the DLL in `Plugins\Inspector\mcp\` (and in this repo under `mcp/`). For Claude Code, in `.mcp.json`:
   ```json
   {
     "mcpServers": {
       "gamehelper-inspector": {
         "type": "stdio",
         "command": "python",
         "args": ["<GameHelper folder>\\Plugins\\Inspector\\mcp\\inspector_mcp.py"]
       }
     }
   }
   ```
3. Without MCP, call the pipe from a shell:
   ```bash
   python mcp/inspector_mcp.py --call status
   python mcp/inspector_mcp.py --call ui_find_text '{"query": "Warding Rune"}'
   ```
   Set `GH_INSPECTOR_PIPE` if you changed the pipe name in the plugin settings.

## Tools

| Tool | Parameters | Returns |
|---|---|---|
| `status` | | Overlay version, game PID, game state, area (id, name, act, town/hideout, level, hash), player id and path, awake entity count, `GameUi` address, mouse position, overlay size. **Call first** to check the overlay is attached and in game. |
| `ui_find_text` | `query`, `root`, `path`, `visible_only`=true, `max_results`=50 | UI elements whose label text or string id contains `query` (case-insensitive), with path, address, rect, text. |
| `ui_tree` | `root`, `path`, `depth`=2, `visible_only`=true, `max_nodes`=500 | A subtree. Hidden children are skipped but counted in `hidden_kids`. |
| `ui_at` | `x`, `y` (default: mouse), `root`, `path`, `max_results`=15 | Visible elements whose rect contains the point, smallest first (like the Element Finder). |
| `dump` | `path`, `depth`=2, `max_items`=50, `private`=false | Any object reached from the static `Core` class, serialized by reflection. |
| `entities` | `contains`, `radius`, `max_results`=100, `components`=false, `include_sleeping`=false | Entities in the current area, nearest first: id, metadata path, type, subtype, state, grid position, distance from the player. Entities without a position come last. |
| `entity` | `id`, `component`, `depth`=2, `max_items`=50, `private`=false | One entity with its components dumped. Components GameHelper has no reader for show only their address. |
| `loaded_files` | `contains`, `max_results`=200 | Files loaded for the current area (`Core.CurrentAreaLoadedFiles`). |
| `read_memory` | `address` (hex), `length`=256 (max 4096) | Hex dump rows: offset, bytes, qwords, ASCII. |

### UI nodes

Each node has:
- `path`: child indexes from the root, written `[41][3][2][1][0][113]`. With the default root (`GameUi`), this is the same form plugins use for fixed paths (`int[] { 41, 3, 2, 1, 0 }`) with `ResolveUiPath`-style lookups.
- `addr`, `visible`, `children` (child count).
- `rect`: `[x, y, w, h]` in overlay screen coordinates (absolute, from `PluginUiElementReflection.TryGetAbsoluteRect`). Only present for visible elements.
- `id`: the element's string id, when it has one.
- `text`: label text (`UiElementBase.ReadLabelText`), when it has any.

`root` is a hex address or `gameui` (default). `path` walks child indexes from that root regardless of visibility.

### Dump paths

Dotted members from `Core`, with `[n]` to index a list and `[key]` to pick a dictionary entry (matched by the key's `ToString()`):
- `States.InGameStateObject.CurrentAreaInstance` (area, player, entity dictionaries)
- `States.InGameStateObject.CurrentAreaInstance.Player`
- `States.InGameStateObject.CurrentWorldInstance.AreaDetails`
- `States.InGameStateObject.GameUi` (the important UI panels)
- `GHSettings`

Past `depth`, objects are shown as `<TypeName>` or `<TypeName count=N>`; ask again with a longer path instead of raising the depth a lot. `private: true` also includes non-public fields and properties, useful when a value isn't exposed publicly.

## Workflow: locating a window for a plugin feature

1. Ask the user to open the window in game.
2. `ui_find_text` with a string visible in it (an item name, a button label) to get the element's path.
3. `ui_tree` on the parent path, `depth` 1-3, to see the siblings: which indexes are rows, which child holds the text or the item.
4. Hard-code the stable part of the path in the plugin, and validate what you find at runtime (visibility, child count, text shape) so a UI change in a game patch shows nothing instead of wrong data. LootValue's `ResolveVisibleRitualRewardGrid` is an example.

## Notes

- The plugin reaches GameHelper's internal memory reader by reflection (`Mem.cs`), as LootValue does.
- Responses can be large: keep `depth`, `max_nodes` and `max_items` small and narrow with `path`.
- Files: `InspectorCore.cs` (plugin and settings UI), `PipeServer.cs` (pipe and request queue), `Tools.cs` (the queries), `Dumper.cs` (reflection to JSON), `Mem.cs` (memory reads), `mcp/inspector_mcp.py` (bridge).
