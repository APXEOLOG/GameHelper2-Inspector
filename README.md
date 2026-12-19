# Inspector (GameHelper2 plugin)

A read-only data inspector for [GameHelper2](https://github.com/Gordin/GameHelper2) (Path of Exile 2 overlay). It lets scripts and AI agents (Claude Code, other MCP clients) ask the running overlay about the game: search the UI tree by text, dump UI subtrees, list entities and their components, dump any GameHelper object, read memory.

Made for plugin development: open a game window, ask "where is the text *Warding Rune* in the UI?", and get the exact child-index path to hard-code in your plugin.

- **Read-only.** No input, no clicks, no memory writes. It only reads what GameHelper already reads.
- **Local, current user only.** Queries go over a Windows named pipe that only your own Windows user can open. No network port.
- **Compatible with:** GameHelper2 3.0.9 or later (PoE2 1.0.0c), Gordin's fork. It uses GameHelper internals, so a GameHelper update may need a new plugin build.

## Install

Needs GameHelper2 **3.0.9 or later**.

### From GameHelper (updates from there too)

1. Open **Settings → Plugins → Add from GitHub** and enter `https://github.com/APXEOLOG/GameHelper2-Inspector`.
2. Confirm the installation, then enable **Inspector** in the plugin list.

### By hand

1. Download `Inspector.zip` from the [latest release](../../releases/latest).
2. Extract it into a new folder `Plugins\Inspector` inside GameHelper, so you get `Plugins\Inspector\Inspector.dll`. The files are at the top level of the zip.
3. Restart GameHelper and enable **Inspector**.

### From source

1. Clone this repo into the `Plugins` folder of a GameHelper2 source checkout:
   ```powershell
   git clone https://github.com/APXEOLOG/GameHelper2-Inspector Plugins\Inspector
   ```
2. Build it (GameHelper2 v3.0.9 or later; it copies itself into the output folder):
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

Raise `<Version>` in `Inspector.csproj`, commit, and push a matching tag (`v1.2.3`). The GitHub workflow builds against the GameHelper2 version pinned in `release.yml`, checks that the tag matches, and attaches `Inspector.zip` and `plugin.json` to the release (GameHelper's updater needs both). That GameHelper2 version also becomes the minimum version in `plugin.json`. Running the workflow manually builds without releasing.

## License

[MIT](LICENSE)
