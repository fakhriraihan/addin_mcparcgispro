using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArcGIS.Core.CIM;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Layouts;
using ArcGIS.Desktop.Mapping;

namespace ArcGISProMcpAddIn.Bridge
{
    internal static class ToolHelpers
    {
        public static readonly JsonSerializerOptions IndentedJson = new()
        {
            WriteIndented = string.Equals(Environment.GetEnvironmentVariable("ARCGIS_MCP_PRETTY"), "1", StringComparison.Ordinal),
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        public static object Prop(string type, string description) => new { type, description };

        public static object EnumProp(string description, params string[] values) => new
        {
            type = "string",
            description,
            @enum = values
        };

        public static object ArrayProp(string description, string itemType = "string") => new
        {
            type = "array",
            description,
            items = new { type = itemType }
        };

        public static object ObjectArrayProp(string description) => new
        {
            type = "array",
            description,
            items = new { type = "object" }
        };

        public static object ObjectProp(string description) => new
        {
            type = "object",
            description
        };

        public static JsonObject TextResult(string text, bool isError = false)
        {
            return new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = text
                    }
                },
                ["isError"] = isError
            };
        }

        public static JsonObject JsonResult(object payload, bool isError = false)
        {
            return TextResult(JsonSerializer.Serialize(payload, IndentedJson), isError);
        }

        public static JsonObject ImageAndTextResult(string summaryText, string base64Data, string mimeType = "image/png")
        {
            return new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = summaryText
                    },
                    new JsonObject
                    {
                        ["type"] = "image",
                        ["data"] = base64Data,
                        ["mimeType"] = mimeType
                    }
                },
                ["isError"] = false
            };
        }

        public static string? GetString(JsonObject args, string key, string? defaultValue = null)
        {
            var node = args[key];
            if (node == null) return defaultValue;
            return node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : node.ToString();
        }

        public static string RequireString(JsonObject args, string key)
        {
            var val = GetString(args, key);
            if (string.IsNullOrWhiteSpace(val))
                throw new ArgumentException($"Missing required parameter '{key}'.");
            return val!;
        }

        public static double? GetDouble(JsonObject args, string key)
        {
            var node = args[key];
            if (node == null) return null;
            if (node is JsonValue jv)
            {
                if (jv.TryGetValue<double>(out var d)) return d;
                if (jv.TryGetValue<int>(out var i)) return i;
                if (jv.TryGetValue<long>(out var l)) return l;
                if (jv.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
            return null;
        }

        public static int? GetInt(JsonObject args, string key)
        {
            var node = args[key];
            if (node == null) return null;
            if (node is JsonValue jv)
            {
                if (jv.TryGetValue<int>(out var i)) return i;
                if (jv.TryGetValue<long>(out var l)) return (int)l;
                if (jv.TryGetValue<double>(out var d)) return (int)d;
                if (jv.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
            return null;
        }

        public static bool GetBool(JsonObject args, string key, bool defaultValue = false)
        {
            var node = args[key];
            if (node == null) return defaultValue;
            if (node is JsonValue jv)
            {
                if (jv.TryGetValue<bool>(out var b)) return b;
                if (jv.TryGetValue<string>(out var s) && bool.TryParse(s, out var parsed)) return parsed;
            }
            return defaultValue;
        }

        /// <summary>Must be called inside QueuedTask.Run.</summary>
        public static Map ResolveMap(string? mapName = null)
        {
            if (string.IsNullOrWhiteSpace(mapName))
            {
                if (MapView.Active?.Map != null)
                    return MapView.Active.Map;
                var firstItem = Project.Current?.GetItems<MapProjectItem>().FirstOrDefault();
                if (firstItem != null)
                    return firstItem.GetMap();
                throw new InvalidOperationException("No active MapView and no maps found in the current project.");
            }

            if (MapView.Active?.Map != null &&
                string.Equals(MapView.Active.Map.Name, mapName, StringComparison.OrdinalIgnoreCase))
            {
                return MapView.Active.Map;
            }

            var item = Project.Current?.GetItems<MapProjectItem>()
                .FirstOrDefault(m => string.Equals(m.Name, mapName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Map or Scene '{mapName}' not found in current project.");

            return item.GetMap();
        }

        /// <summary>Must be called inside QueuedTask.Run.</summary>
        public static Layer FindLayer(Map map, string layerName)
        {
            var all = map.GetLayersAsFlattenedList();
            return all.FirstOrDefault(l => string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(l => string.Equals(l.URI, layerName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Layer '{layerName}' not found in map '{map.Name}'.");
        }

        /// <summary>Must be called inside QueuedTask.Run.</summary>
        public static FeatureLayer FindFeatureLayer(Map map, string layerName)
        {
            return FindLayer(map, layerName) as FeatureLayer
                ?? throw new InvalidOperationException($"Layer '{layerName}' is not a FeatureLayer.");
        }

        /// <summary>Must be called inside QueuedTask.Run.</summary>
        public static StandaloneTable FindStandaloneTable(Map map, string tableName)
        {
            return map.GetStandaloneTablesAsFlattenedList()
                .FirstOrDefault(t => string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Standalone table '{tableName}' not found in map '{map.Name}'.");
        }

        /// <summary>Must be called inside QueuedTask.Run.</summary>
        public static Layout ResolveLayout(string? layoutName = null)
        {
            if (string.IsNullOrWhiteSpace(layoutName))
            {
                if (LayoutView.Active?.Layout != null)
                    return LayoutView.Active.Layout;
                var first = Project.Current?.GetItems<LayoutProjectItem>().FirstOrDefault();
                if (first != null)
                    return first.GetLayout();
                throw new InvalidOperationException("No active LayoutView and no layouts found in the current project.");
            }

            if (LayoutView.Active?.Layout != null &&
                string.Equals(LayoutView.Active.Layout.Name, layoutName, StringComparison.OrdinalIgnoreCase))
            {
                return LayoutView.Active.Layout;
            }

            var item = Project.Current?.GetItems<LayoutProjectItem>()
                .FirstOrDefault(l => string.Equals(l.Name, layoutName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Layout '{layoutName}' not found in current project.");
            return item.GetLayout();
        }

        /// <summary>Parses '#RRGGBB', '#AARRGGBB', or common color names into CIMColor.</summary>
        public static CIMColor ParseColor(string? colorSpec, float defaultAlpha = 100f)
        {
            if (string.IsNullOrWhiteSpace(colorSpec))
                return ColorFactory.Instance.CreateRGBColor(0, 122, 204, defaultAlpha);

            var clean = colorSpec!.Trim();
            if (clean.StartsWith("#"))
            {
                var hex = clean.Substring(1);
                if (hex.Length == 6 &&
                    byte.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, null, out var r) &&
                    byte.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, null, out var g) &&
                    byte.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, null, out var b))
                {
                    return ColorFactory.Instance.CreateRGBColor(r, g, b, defaultAlpha);
                }
                if (hex.Length == 8 &&
                    byte.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, null, out var a8) &&
                    byte.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, null, out var r8) &&
                    byte.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, null, out var g8) &&
                    byte.TryParse(hex.Substring(6, 2), NumberStyles.HexNumber, null, out var b8))
                {
                    return ColorFactory.Instance.CreateRGBColor(r8, g8, b8, (float)Math.Round(a8 / 255.0 * 100.0));
                }
            }

            return clean.ToLowerInvariant() switch
            {
                "red" => ColorFactory.Instance.CreateRGBColor(220, 38, 38, defaultAlpha),
                "green" => ColorFactory.Instance.CreateRGBColor(22, 163, 74, defaultAlpha),
                "blue" => ColorFactory.Instance.CreateRGBColor(37, 99, 235, defaultAlpha),
                "yellow" => ColorFactory.Instance.CreateRGBColor(234, 179, 8, defaultAlpha),
                "orange" => ColorFactory.Instance.CreateRGBColor(234, 88, 12, defaultAlpha),
                "purple" => ColorFactory.Instance.CreateRGBColor(147, 51, 234, defaultAlpha),
                "cyan" => ColorFactory.Instance.CreateRGBColor(6, 182, 212, defaultAlpha),
                "white" => ColorFactory.Instance.CreateRGBColor(255, 255, 255, defaultAlpha),
                "gray" or "grey" => ColorFactory.Instance.CreateRGBColor(120, 120, 120, defaultAlpha),
                "black" => ColorFactory.Instance.CreateRGBColor(0, 0, 0, defaultAlpha),
                "transparent" or "none" => ColorFactory.Instance.CreateRGBColor(0, 0, 0, 0f),
                _ => ColorFactory.Instance.CreateRGBColor(0, 122, 204, defaultAlpha)
            };
        }

        /// <summary>Deep-merges patch JsonObject onto target JsonObject in-place.</summary>
        public static void DeepMergeJson(JsonObject target, JsonObject patch)
        {
            foreach (var kv in patch)
            {
                if (kv.Value is JsonObject patchObj && target[kv.Key] is JsonObject targetObj)
                {
                    DeepMergeJson(targetObj, patchObj);
                }
                else
                {
                    target[kv.Key] = kv.Value?.DeepClone();
                }
            }
        }
    }
}
