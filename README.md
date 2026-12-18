# Inspector (GameHelper2 plugin)

A read-only data inspector for [GameHelper2](https://github.com/Gordin/GameHelper2) (Path of Exile 2 overlay). It lets scripts and AI agents (Claude Code, other MCP clients) ask the running overlay about the game: search the UI tree by text, dump UI subtrees, list entities and their components, dump any GameHelper object, read memory.

Made for plugin development: open a game window, ask "where is the text *Warding Rune* in the UI?", and get the exact child-index path to hard-code in your plugin.

- **Read-only.** No input, no clicks, no memory writes. It only reads what GameHelper already reads.
- **Local, current user only.** Queries go over a Windows named pipe that only your own Windows user can open. No network port.
- **Compatible with:** GameHelper2 3.0.8 (PoE2 1.0.0c), Gordin's fork. It uses GameHelper internals, so a GameHelper update may need a new plugin build.

## Install

### Release zip

1. Download `Inspector.zip` from [Releases](../../releases).
2. Extract it into your GameHelper's `Plugins` folder, so you get `Plugins\Inspector\Inspector.dll`.
3. Restart GameHelper and enable **Inspector** in the plugin list.

### From source

1. Clone this repo into the `Plugins` folder of a GameHelper2 source checkout:
   ```powershell
   git clone https://github.com/APXEOLOG/GameHelper2-Inspector Plugins\Inspector
   ```
2. Build it (it copies itself into GameHelper's output folder):
   ```powershell
   dotnet build Plugins\Inspector\Inspector.csproj -c Release
   ```
   GameHelper2's `pull-external-plugins.bat` updates it together with your other external plugins.

Config: `Plugins\Inspector\config\settings.txt` (pipe name, per-frame time budget).

## Use with an AI agent (MCP)

`Plugins\Inspector\mcp\inspector_mcp.py` is an MCP server (Python 3, no packages needed). For Claude Code, add to your project's `.mcp.json`:

```json
{
  "mcpServers": {
    "gamehelper-inspector": {
      "type": "stdio",
      "command": "python",
      "args": ["C:\\path\\to\\GameHelper\\Plugins\\Inspector\\mcp\\inspector_mcp.py"]
    }
  }
}
```

Without MCP, from a shell:

```powershell
python Plugins\Inspector\mcp\inspector_mcp.py --call status
python Plugins\Inspector\mcp\inspector_mcp.py --call ui_find_text '{\"query\": \"Warding Rune\"}'
```

Tools: `status`, `ui_find_text`, `ui_tree`, `ui_at`, `dump`, `entities`, `entity`, `loaded_files`, `read_memory`. Parameters, output format and a workflow for locating UI elements are in [AGENTS.md](AGENTS.md), written for agents.

## Releasing (maintainers)

Push a tag like `v1.0.0`: the GitHub workflow builds against Gordin/GameHelper2 `main` and attaches `Inspector.zip` to a release. Running the workflow manually builds without releasing.

## License

[MIT](LICENSE)
