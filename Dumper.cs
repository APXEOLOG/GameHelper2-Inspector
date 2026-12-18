// <copyright file="Dumper.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace Inspector
{
    using System.Collections;
    using System.Numerics;
    using System.Reflection;
    using System.Text.Json.Nodes;
    using System.Text.RegularExpressions;
    using GameHelper;

    /// <summary>
    ///     Turns GameHelper objects into JSON by reflection, with depth and item limits.
    ///     Paths look like <c>States.InGameStateObject.CurrentAreaInstance.Player</c>, with
    ///     <c>[3]</c> to index a list and <c>[key]</c> to pick a dictionary entry.
    /// </summary>
    internal sealed class Dumper
    {
        private const BindingFlags Public = BindingFlags.Instance | BindingFlags.Public;
        private const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Regex Segment = new(@"^(?<name>[^\[\]]*)(?:\[(?<idx>[^\]]*)\])*$", RegexOptions.Compiled);
        private readonly int maxDepth;
        private readonly int maxItems;
        private readonly bool includePrivate;
        private readonly HashSet<object> onStack = new(ReferenceEqualityComparer.Instance);

        public Dumper(int maxDepth, int maxItems, bool includePrivate)
        {
            this.maxDepth = Math.Clamp(maxDepth, 0, 8);
            this.maxItems = Math.Clamp(maxItems, 1, 2000);
            this.includePrivate = includePrivate;
        }

        /// <summary>Resolves a dotted path starting at the static <see cref="Core" /> class.</summary>
        public static object? Resolve(string path)
        {
            object? current = null;
            var type = typeof(Core);
            var first = true;
            foreach (var raw in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var match = Segment.Match(raw);
                if (!match.Success) throw new ArgumentException($"bad path segment '{raw}'");
                var name = match.Groups["name"].Value;
                if (name.Length > 0 && !(first && name == "Core"))
                {
                    current = GetMember(first ? null : current, first ? type : current?.GetType(), name);
                }

                first = false;
                foreach (Capture idx in match.Groups["idx"].Captures)
                {
                    current = Index(current, idx.Value);
                }
            }

            return current;
        }

        public JsonNode? Dump(object? value) => this.Dump(value, 0);

        private static object? GetMember(object? target, Type? type, string name)
        {
            if (type == null) throw new ArgumentException($"cannot read '{name}' of null");
            var flags = (target == null ? BindingFlags.Static : BindingFlags.Instance) | BindingFlags.Public | BindingFlags.NonPublic;
            for (var t = type; t != null; t = t.BaseType)
            {
                var prop = t.GetProperty(name, flags | BindingFlags.DeclaredOnly);
                if (prop != null && prop.GetIndexParameters().Length == 0) return prop.GetValue(target);
                var field = t.GetField(name, flags | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(target);
            }

            throw new ArgumentException($"{type.Name} has no member '{name}'");
        }

        private static object? Index(object? current, string key)
        {
            switch (current)
            {
                case null:
                    throw new ArgumentException($"cannot index null with [{key}]");
                case IDictionary dict:
                    foreach (DictionaryEntry e in dict)
                    {
                        if (string.Equals(e.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase)) return e.Value;
                    }

                    throw new ArgumentException($"no key '{key}'");
                case IEnumerable seq when int.TryParse(key, out var i):
                    var n = 0;
                    foreach (var item in seq)
                    {
                        if (n++ == i) return item is DictionaryEntry de ? de.Value : item;
                    }

                    throw new ArgumentException($"index {i} out of range");
                case IEnumerable seq:
                    // Dictionaries that are not IDictionary (e.g. ConcurrentDictionary enumerates KeyValuePairs).
                    foreach (var item in seq)
                    {
                        var t = item?.GetType();
                        if (t is { IsGenericType: true } && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) &&
                            string.Equals(t.GetProperty("Key")!.GetValue(item)?.ToString(), key, StringComparison.OrdinalIgnoreCase))
                        {
                            return t.GetProperty("Value")!.GetValue(item);
                        }
                    }

                    throw new ArgumentException($"no key '{key}'");
                default:
                    throw new ArgumentException($"{current.GetType().Name} is not indexable");
            }
        }

        private static string Hex(IntPtr p) => "0x" + p.ToInt64().ToString("X");

        private JsonNode? Dump(object? value, int depth)
        {
            switch (value)
            {
                case null: return null;
                case string s: return s.Length > 4000 ? s[..4000] + "…" : s;
                case bool b: return b;
                case char c: return c.ToString();
                case IntPtr p: return Hex(p);
                case UIntPtr up: return "0x" + up.ToUInt64().ToString("X");
                case Enum e: return e.ToString();
                case float f: return float.IsFinite(f) ? f : f.ToString();
                case double d: return double.IsFinite(d) ? d : d.ToString();
                case decimal m: return m;
                case sbyte or byte or short or ushort or int or uint or long or ulong:
                    return JsonValue.Create(Convert.ToDecimal(value));
                case Vector2 v2: return new JsonObject { ["x"] = v2.X, ["y"] = v2.Y };
                case Vector3 v3: return new JsonObject { ["x"] = v3.X, ["y"] = v3.Y, ["z"] = v3.Z };
                case Vector4 v4: return new JsonObject { ["x"] = v4.X, ["y"] = v4.Y, ["z"] = v4.Z, ["w"] = v4.W };
                case DateTime dt: return dt.ToString("O");
                case TimeSpan ts: return ts.ToString();
                case Type t: return "type " + t.FullName;
                case Delegate or MemberInfo or Assembly: return "<" + value.GetType().Name + ">";
            }

            var type = value.GetType();
            if (depth >= this.maxDepth)
            {
                return value is ICollection col ? $"<{Short(type)} count={col.Count}>" : $"<{Short(type)}>";
            }

            if (!type.IsValueType && !this.onStack.Add(value)) return $"<cycle {Short(type)}>";
            try
            {
                if (value is IEnumerable seq) return this.DumpSequence(seq, type, depth);
                return this.DumpObject(value, type, depth);
            }
            finally
            {
                if (!type.IsValueType) this.onStack.Remove(value);
            }
        }

        private JsonNode DumpSequence(IEnumerable seq, Type type, int depth)
        {
            var isMap = seq is IDictionary || type.GetInterfaces().Any(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>));
            var count = 0;
            if (isMap)
            {
                var obj = new JsonObject();
                foreach (var item in seq)
                {
                    if (count++ >= this.maxItems) continue;
                    object? k, v;
                    if (item is DictionaryEntry de) (k, v) = (de.Key, de.Value);
                    else
                    {
                        var it = item!.GetType();
                        k = it.GetProperty("Key")?.GetValue(item);
                        v = it.GetProperty("Value")?.GetValue(item);
                    }

                    var key = k is IntPtr kp ? Hex(kp) : k?.ToString() ?? "null";
                    obj[obj.ContainsKey(key) ? $"{key}#{count}" : key] = this.Dump(v, depth + 1);
                }

                obj["_count"] = count;
                return obj;
            }

            var arr = new JsonArray();
            foreach (var item in seq)
            {
                if (count++ < this.maxItems) arr.Add(this.Dump(item, depth + 1));
            }

            if (count > this.maxItems) arr.Add($"… {count - this.maxItems} more (total {count})");
            return arr;
        }

        private JsonNode DumpObject(object value, Type type, int depth)
        {
            var obj = new JsonObject { ["_type"] = Short(type) };
            var flags = this.includePrivate ? All : Public;
            var seen = new HashSet<string>();
            for (var t = type; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
            {
                foreach (var prop in t.GetProperties(flags | BindingFlags.DeclaredOnly))
                {
                    if (prop.GetIndexParameters().Length > 0 || prop.GetMethod == null || !seen.Add(prop.Name)) continue;
                    if (!this.includePrivate && !prop.GetMethod.IsPublic) continue;
                    obj[prop.Name] = this.SafeGet(() => prop.GetValue(value), depth);
                }

                foreach (var field in t.GetFields(flags | BindingFlags.DeclaredOnly))
                {
                    if (field.Name.Contains('<') || !seen.Add(field.Name)) continue; // skip auto-property backing fields
                    obj[field.Name] = this.SafeGet(() => field.GetValue(value), depth);
                }
            }

            return obj;
        }

        private JsonNode? SafeGet(Func<object?> getter, int depth)
        {
            try
            {
                return this.Dump(getter(), depth + 1);
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException { InnerException: { } ie } ? ie : ex;
                return $"!{inner.GetType().Name}: {inner.Message}";
            }
        }

        private static string Short(Type t) => t.IsGenericType
            ? t.Name[..t.Name.IndexOf('`')] + "<" + string.Join(",", t.GetGenericArguments().Select(Short)) + ">"
            : t.Name;
    }
}
