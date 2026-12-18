// <copyright file="Tools.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace Inspector
{
    using System.Globalization;
    using System.Numerics;
    using System.Reflection;
    using System.Text;
    using System.Text.Json.Nodes;
    using GameHelper;
    using GameHelper.Plugin;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.RemoteObjects.UiElement;
    using GameOffsets.Natives;
    using GameOffsets.Objects.UiElement;
    using ImGuiNET;

    /// <summary>
    ///     The read-only queries. Every method runs on the render thread.
    /// </summary>
    internal static class Tools
    {
        public static JsonNode? Run(string method, JsonObject p) => method switch
        {
            "status" => Status(),
            "ui_tree" => UiTree(p),
            "ui_find_text" => UiFindText(p),
            "ui_at" => UiAt(p),
            "dump" => Dump(p),
            "entities" => Entities(p),
            "entity" => EntityDetail(p),
            "loaded_files" => LoadedFiles(p),
            "read_memory" => ReadMemory(p),
            _ => throw new ArgumentException($"unknown method '{method}'"),
        };

        // ---------- helpers ----------
        private static string Hex(IntPtr p) => "0x" + p.ToInt64().ToString("X");

        private static int Int(JsonObject p, string key, int def) => p[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : def;

        private static bool Bool(JsonObject p, string key, bool def) => p[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;

        private static string? Str(JsonObject p, string key) => p[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        private static IntPtr ParseAddress(string s)
        {
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            return new IntPtr(long.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        private static IntPtr GameUiRoot => Core.States.InGameStateObject.GameUi.Address;

        /// <summary>Resolves params root (hex address, default GameUi) + path (child indexes).</summary>
        private static (IntPtr Address, List<int> Path) ResolveRoot(JsonObject p)
        {
            var rootText = Str(p, "root");
            var root = string.IsNullOrEmpty(rootText) || rootText.Equals("gameui", StringComparison.OrdinalIgnoreCase)
                ? GameUiRoot
                : ParseAddress(rootText);
            if (root == IntPtr.Zero) throw new InvalidOperationException("GameUi not available (not in game?)");
            var path = new List<int>();
            if (p["path"] is JsonArray arr)
            {
                foreach (var n in arr)
                {
                    var idx = n!.GetValue<int>();
                    var kids = Children(root);
                    if (idx < 0 || idx >= kids.Length) throw new ArgumentException($"path index {idx} out of range at {string.Concat(path.Select(i => $"[{i}]"))} ({kids.Length} children)");
                    root = kids[idx];
                    path.Add(idx);
                }
            }

            return (root, path);
        }

        private static IntPtr[] Children(IntPtr address) =>
            Mem.TryRead<UiElementBaseOffset>(address, out var o) ? Mem.ReadPtrVector(o.ChildrensPtr) : Array.Empty<IntPtr>();

        private static string PathText(IEnumerable<int> path) => string.Concat(path.Select(i => $"[{i}]"));

        private sealed record UiNode(IntPtr Address, UiElementBaseOffset Data, IntPtr[] Kids, bool Visible);

        private static UiNode? ReadNode(IntPtr address)
        {
            if (!Mem.TryRead<UiElementBaseOffset>(address, out var o)) return null;
            return new UiNode(address, o, Mem.ReadPtrVector(o.ChildrensPtr), UiElementBaseFuncs.IsVisibleChecker(o.Flags));
        }

        private static JsonObject NodeJson(UiNode n, IReadOnlyList<int> path, bool withText = true)
        {
            var j = new JsonObject
            {
                ["path"] = PathText(path),
                ["addr"] = Hex(n.Address),
                ["visible"] = n.Visible,
                ["children"] = n.Kids.Length,
            };
            if (PluginUiElementReflection.TryGetAbsoluteRect(n.Address, out var pos, out var size))
            {
                j["rect"] = new JsonArray(MathF.Round(pos.X), MathF.Round(pos.Y), MathF.Round(size.X), MathF.Round(size.Y));
            }

            var id = Mem.ReadWString(n.Data.StringIdPtr);
            if (id.Length > 0 && IsPrintable(id)) j["id"] = id;
            if (withText)
            {
                var text = UiElementBase.ReadLabelText(n.Address);
                if (text.Length > 0 && IsPrintable(text)) j["text"] = text.Length > 300 ? text[..300] + "…" : text;
            }

            return j;
        }

        private static bool IsPrintable(string s) => s.All(c => !char.IsControl(c) || c is '\n' or '\r' or '\t');

        /// <summary>Breadth-first walk. Visitor returns false to stop.</summary>
        private static int Walk(IntPtr root, List<int> rootPath, bool visibleOnly, int maxNodes, Func<UiNode, List<int>, bool> visit)
        {
            var queue = new Queue<(IntPtr, List<int>)>();
            queue.Enqueue((root, rootPath));
            var seen = new HashSet<IntPtr>();
            var count = 0;
            while (queue.Count > 0 && count < maxNodes)
            {
                var (addr, path) = queue.Dequeue();
                if (!seen.Add(addr)) continue;
                var n = ReadNode(addr);
                if (n == null || (visibleOnly && !n.Visible)) continue;
                count++;
                if (!visit(n, path)) break;
                for (var i = 0; i < n.Kids.Length; i++)
                {
                    queue.Enqueue((n.Kids[i], new List<int>(path) { i }));
                }
            }

            return count;
        }

        // ---------- tools ----------
        private static JsonNode Status()
        {
            var states = Core.States;
            var ig = states.InGameStateObject;
            var area = ig.CurrentAreaInstance;
            var world = ig.CurrentWorldInstance.AreaDetails;
            var mouse = ImGui.GetMousePos();
            var display = ImGui.GetIO().DisplaySize;
            return new JsonObject
            {
                ["overlay_version"] = Core.GetVersion(),
                ["game_pid"] = Core.Process.Pid,
                ["game_state"] = states.GameCurrentState.ToString(),
                ["area"] = new JsonObject
                {
                    ["id"] = world.Id,
                    ["name"] = world.Name,
                    ["act"] = world.Act,
                    ["is_town"] = world.IsTown,
                    ["is_hideout"] = world.IsHideout,
                    ["level"] = area.CurrentAreaLevel,
                    ["hash"] = area.AreaHash,
                },
                ["player"] = new JsonObject { ["id"] = area.Player.Id, ["path"] = area.Player.Path },
                ["awake_entities"] = area.AwakeEntities.Count,
                ["game_ui"] = Hex(GameUiRoot),
                ["mouse"] = new JsonArray(MathF.Round(mouse.X), MathF.Round(mouse.Y)),
                ["overlay_size"] = new JsonArray(display.X, display.Y),
            };
        }

        private static JsonNode UiTree(JsonObject p)
        {
            var (root, path) = ResolveRoot(p);
            var depth = Math.Clamp(Int(p, "depth", 2), 0, 12);
            var visibleOnly = Bool(p, "visible_only", true);
            var maxNodes = Math.Clamp(Int(p, "max_nodes", 500), 1, 5000);
            var budget = maxNodes;

            JsonObject? Build(IntPtr addr, List<int> nodePath, int level)
            {
                var n = ReadNode(addr);
                if (n == null || budget-- <= 0) return null;
                var j = NodeJson(n, nodePath);
                if (level < depth && n.Kids.Length > 0)
                {
                    var kids = new JsonArray();
                    var hidden = 0;
                    for (var i = 0; i < n.Kids.Length; i++)
                    {
                        if (budget <= 0)
                        {
                            kids.Add($"… truncated at max_nodes");
                            break;
                        }

                        if (visibleOnly && (!Mem.TryRead<UiElementBaseOffset>(n.Kids[i], out var ko) || !UiElementBaseFuncs.IsVisibleChecker(ko.Flags)))
                        {
                            hidden++;
                            continue;
                        }

                        var child = Build(n.Kids[i], new List<int>(nodePath) { i }, level + 1);
                        if (child != null) kids.Add(child);
                    }

                    j["kids"] = kids;
                    if (hidden > 0) j["hidden_kids"] = hidden;
                }

                return j;
            }

            return Build(root, path, 0) ?? throw new InvalidOperationException("root unreadable");
        }

        private static JsonNode UiFindText(JsonObject p)
        {
            var query = Str(p, "query") ?? throw new ArgumentException("query required");
            var (root, path) = ResolveRoot(p);
            var visibleOnly = Bool(p, "visible_only", true);
            var max = Math.Clamp(Int(p, "max_results", 50), 1, 500);
            var maxNodes = Math.Clamp(Int(p, "max_nodes", 200_000), 1, 1_000_000);
            var results = new JsonArray();
            var scanned = Walk(root, path, visibleOnly, maxNodes, (n, np) =>
            {
                var text = UiElementBase.ReadLabelText(n.Address);
                var id = Mem.ReadWString(n.Data.StringIdPtr);
                if (text.Contains(query, StringComparison.OrdinalIgnoreCase) || id.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(NodeJson(n, np));
                }

                return results.Count < max;
            });
            return new JsonObject { ["scanned"] = scanned, ["matches"] = results };
        }

        private static JsonNode UiAt(JsonObject p)
        {
            Vector2 point;
            if (p["x"] != null && p["y"] != null) point = new Vector2(Int(p, "x", 0), Int(p, "y", 0));
            else point = ImGui.GetMousePos();
            var (root, path) = ResolveRoot(p);
            var max = Math.Clamp(Int(p, "max_results", 15), 1, 100);
            var hits = new List<(float Area, JsonObject Json)>();
            Walk(root, path, true, 300_000, (n, np) =>
            {
                if (PluginUiElementReflection.TryGetAbsoluteRect(n.Address, out var pos, out var size) &&
                    point.X >= pos.X && point.Y >= pos.Y && point.X <= pos.X + size.X && point.Y <= pos.Y + size.Y)
                {
                    hits.Add((size.X * size.Y, NodeJson(n, np)));
                }

                return true;
            });
            var arr = new JsonArray();
            foreach (var h in hits.OrderBy(h => h.Area).Take(max)) arr.Add(h.Json);
            return new JsonObject { ["point"] = new JsonArray(point.X, point.Y), ["hits"] = arr, ["total_hits"] = hits.Count };
        }

        private static JsonNode? Dump(JsonObject p)
        {
            var path = Str(p, "path") ?? "States.InGameStateObject";
            var value = Dumper.Resolve(path);
            return new Dumper(Int(p, "depth", 2), Int(p, "max_items", 50), Bool(p, "private", false)).Dump(value);
        }

        private static readonly MethodInfo? ComponentPairs =
            typeof(Entity).GetMethod("GetComponentAddressPairs", BindingFlags.Instance | BindingFlags.NonPublic);

        private static List<KeyValuePair<string, IntPtr>> Components(Entity e) =>
            (ComponentPairs?.Invoke(e, null) as IEnumerable<KeyValuePair<string, IntPtr>>)?.ToList() ?? new();

        private static JsonObject EntityJson(Entity e, Entity player, bool withComponents)
        {
            var j = new JsonObject
            {
                ["id"] = e.Id,
                ["path"] = e.Path,
                ["addr"] = Hex(e.Address),
                ["type"] = e.EntityType.ToString(),
                ["subtype"] = e.EntitySubtype.ToString(),
                ["state"] = e.EntityState.ToString(),
                ["valid"] = e.IsValid,
            };
            if (e.TryGetComponent<Render>(out var r))
            {
                j["grid"] = new JsonArray(MathF.Round(r.GridPosition.X), MathF.Round(r.GridPosition.Y));
                j["distance"] = player.Address == IntPtr.Zero ? null : e.DistanceFrom(player);
            }

            if (withComponents) j["components"] = new JsonArray(Components(e).Select(kv => (JsonNode)kv.Key).ToArray());
            return j;
        }

        private static IEnumerable<Entity> AllEntities(bool includeSleeping)
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            var list = area.AwakeEntities.Values.AsEnumerable();
            return includeSleeping ? list.Concat(area.SleepingEntities.Values) : list;
        }

        private static JsonNode Entities(JsonObject p)
        {
            var contains = Str(p, "contains");
            var radius = Int(p, "radius", 0);
            var max = Math.Clamp(Int(p, "max_results", 100), 1, 2000);
            var withComponents = Bool(p, "components", false);
            var player = Core.States.InGameStateObject.CurrentAreaInstance.Player;
            var rows = new List<(int Dist, JsonObject Json)>();
            foreach (var e in AllEntities(Bool(p, "include_sleeping", false)))
            {
                if (contains != null && !(e.Path ?? string.Empty).Contains(contains, StringComparison.OrdinalIgnoreCase)) continue;
                // Entities without a Render component have no position: sort them last, drop them when a radius is set.
                var dist = player.Address != IntPtr.Zero && e.TryGetComponent<Render>(out _) ? e.DistanceFrom(player) : int.MaxValue;
                if (radius > 0 && dist > radius) continue;
                rows.Add((dist, EntityJson(e, player, withComponents)));
            }

            var arr = new JsonArray();
            foreach (var r in rows.OrderBy(r => r.Dist).Take(max)) arr.Add(r.Json);
            return new JsonObject { ["total"] = rows.Count, ["entities"] = arr };
        }

        private static JsonNode EntityDetail(JsonObject p)
        {
            var id = (uint)Int(p, "id", -1);
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            var entity = id == area.Player.Id ? area.Player : AllEntities(true).FirstOrDefault(e => e.Id == id)
                ?? throw new ArgumentException($"entity {id} not found");
            var dumper = new Dumper(Int(p, "depth", 2), Int(p, "max_items", 50), Bool(p, "private", false));
            var j = EntityJson(entity, area.Player, false);
            var only = Str(p, "component");
            var comps = new JsonObject();
            var asm = typeof(Render).Assembly;
            var tryGet = typeof(Entity).GetMethod(nameof(Entity.TryGetComponent))!;
            foreach (var (name, addr) in Components(entity))
            {
                if (only != null && !name.Equals(only, StringComparison.OrdinalIgnoreCase)) continue;
                var type = asm.GetType($"GameHelper.RemoteObjects.Components.{name}");
                if (type == null)
                {
                    comps[name] = new JsonObject { ["addr"] = Hex(addr), ["_note"] = "no GameHelper reader for this component" };
                    continue;
                }

                var args = new object?[] { null, true };
                comps[name] = tryGet.MakeGenericMethod(type).Invoke(entity, args) is true
                    ? dumper.Dump(args[0])
                    : new JsonObject { ["addr"] = Hex(addr), ["_note"] = "read failed" };
            }

            j["components"] = comps;
            return j;
        }

        private static JsonNode LoadedFiles(JsonObject p)
        {
            var contains = Str(p, "contains") ?? string.Empty;
            var max = Math.Clamp(Int(p, "max_results", 200), 1, 5000);
            var names = Core.CurrentAreaLoadedFiles.PathNames.Keys
                .Where(k => k.Contains(contains, StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new JsonObject
            {
                ["total"] = names.Count,
                ["files"] = new JsonArray(names.Take(max).Select(n => (JsonNode)n).ToArray()),
            };
        }

        private static JsonNode ReadMemory(JsonObject p)
        {
            var address = ParseAddress(Str(p, "address") ?? throw new ArgumentException("address required"));
            var length = Math.Clamp(Int(p, "length", 256), 1, 4096);
            var bytes = Mem.ReadArray<byte>(address, length);
            if (bytes.Length == 0) throw new InvalidOperationException("unreadable");
            var lines = new JsonArray();
            for (var off = 0; off < bytes.Length; off += 16)
            {
                var n = Math.Min(16, bytes.Length - off);
                var sb = new StringBuilder($"+{off:X4}  ");
                for (var i = 0; i < 16; i++) sb.Append(i < n ? $"{bytes[off + i]:X2} " : "   ");
                sb.Append(" |");
                for (var q = 0; q + 8 <= n; q += 8) sb.Append(' ').Append($"{BitConverter.ToInt64(bytes, off + q):X16}");
                sb.Append(" | ");
                for (var i = 0; i < n; i++) sb.Append(bytes[off + i] is >= 32 and < 127 ? (char)bytes[off + i] : '.');
                lines.Add(sb.ToString());
            }

            return new JsonObject { ["address"] = Hex(address), ["length"] = bytes.Length, ["hex"] = lines };
        }
    }
}
