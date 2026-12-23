using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class LayerAndTocModule : IToolModule
    {
        public string Category => "Layers, Tables, TOC & Basemap";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_list_layers", "Layers, Tables, TOC & Basemap",
                "List all layers, group layers, elevation surfaces, and standalone tables in a Map or 3D Scene with visibility, opacity, scale range, CRS, definition query, selection count, and feature count.",
                new Dictionary<string, object>
                {
                    ["map_name"] = Prop("string", "Optional Map/Scene name (default: active map)."),
                    ["include_counts"] = Prop("boolean", "Include total feature counts for feature layers (default true).")
                }, Array.Empty<string>()),

            new("arcgis_add_layer", "Layers, Tables, TOC & Basemap",
                "Add a dataset (shapefile, FileGDB feature class, GeoPackage, raster, .lyrx, CSV/DBF standalone table, or FeatureServer/MapServer/WMS URL) to a Map or GroupLayer.",
                new Dictionary<string, object>
                {
                    ["source_path"] = Prop("string", "Full file path, geodatabase dataset path, or web service URL."),
                    ["layer_name"] = Prop("string", "Optional custom display name for the added layer/table."),
                    ["group_layer"] = Prop("string", "Optional target GroupLayer name to place the layer inside."),
                    ["as_table"] = Prop("boolean", "Force adding as a StandaloneTable (auto-detected for .csv/.dbf/.txt)."),
                    ["map_name"] = Prop("string", "Optional target Map/Scene name (default: active map).")
                }, new[] { "source_path" }),

            new("arcgis_set_layer_visibility", "Layers, Tables, TOC & Basemap",
                "Quickly show or hide one or more layers in the active map by name.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Name of the layer."),
                    ["visible"] = Prop("boolean", "True to show the layer, false to hide it."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "layer_name", "visible" }),

            new("arcgis_set_layer_properties", "Layers, Tables, TOC & Basemap",
                "Configure layer properties: visibility, rename, transparency (0-100%), SQL definition query filter, min/max scale visibility, selectable, and editable flags.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Target layer name."),
                    ["new_name"] = Prop("string", "Optional new display name."),
                    ["visible"] = Prop("boolean", "Optional visibility toggle."),
                    ["transparency"] = Prop("number", "Optional layer transparency percentage (0 = opaque, 100 = fully transparent)."),
                    ["definition_query"] = Prop("string", "Optional SQL WHERE definition query to filter displayed features (pass '' to clear)."),
                    ["min_scale"] = Prop("number", "Optional minimum scale denominator (0 to clear)."),
                    ["max_scale"] = Prop("number", "Optional maximum scale denominator (0 to clear)."),
                    ["selectable"] = Prop("boolean", "Optional flag whether features can be interactively selected."),
                    ["editable"] = Prop("boolean", "Optional flag whether layer is editable."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "layer_name" }),

            new("arcgis_manage_toc", "Layers, Tables, TOC & Basemap",
                "Organize the Table of Contents: create group layers, move/reorder layers, move a layer into a group, or remove layers/standalone tables.",
                new Dictionary<string, object>
                {
                    ["action"] = EnumProp("TOC action to execute.", "create_group", "move_to_index", "move_to_group", "remove_layer", "remove_table"),
                    ["layer_name"] = Prop("string", "Target layer or standalone table name."),
                    ["group_name"] = Prop("string", "Group layer name (for create_group or move_to_group)."),
                    ["index"] = Prop("integer", "0-based position index in the TOC container (default 0 = top)."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "action" }),

            new("arcgis_set_basemap", "Layers, Tables, TOC & Basemap",
                "Set or replace the Basemap of a Map or 3D Scene.",
                new Dictionary<string, object>
                {
                    ["basemap"] = EnumProp("Predefined ArcGIS Pro basemap.", "Topographic", "Imagery", "Streets", "DarkGray", "LightGray", "Oceans", "Terrain", "NationalGeographic", "OpenStreetMap", "None"),
                    ["map_name"] = Prop("string", "Optional Map/Scene name (default: active map).")
                }, new[] { "basemap" })
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_list_layers" => ListLayersAsync(args),
                "arcgis_add_layer" => AddLayerAsync(args),
                "arcgis_set_layer_visibility" => SetLayerVisibilityAsync(args),
                "arcgis_set_layer_properties" => SetLayerPropertiesAsync(args),
                "arcgis_manage_toc" => ManageTocAsync(args),
                "arcgis_set_basemap" => SetBasemapAsync(args),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static Task<JsonObject> ListLayersAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var includeCounts = GetBool(args, "include_counts", defaultValue: true);

                var layers = map.GetLayersAsFlattenedList().Select(l =>
                {
                    long? featureCount = null;
                    int? selectionCount = null;
                    string? shapeType = null;
                    string? defQuery = null;
                    bool? isEditable = null;
                    bool? isSelectable = null;

                    if (l is FeatureLayer fl)
                    {
                        shapeType = fl.ShapeType.ToString();
                        defQuery = fl.DefinitionQuery;
                        selectionCount = fl.SelectionCount;
                        isEditable = fl.IsEditable;
                        isSelectable = fl.IsSelectable;
                        if (includeCounts)
                        {
                            try { using var fc = fl.GetFeatureClass(); featureCount = fc?.GetCount(); }
                            catch { featureCount = null; }
                        }
                    }

                    int? wkid = null;
                    try { wkid = l.GetSpatialReference()?.Wkid; } catch { }

                    return new
                    {
                        name = l.Name,
                        type = l.GetType().Name,
                        parentGroup = (l.Parent as Layer)?.Name,
                        uri = l.URI,
                        isVisible = l.IsVisible,
                        transparency = l.Transparency,
                        minScale = l.MinScale,
                        maxScale = l.MaxScale,
                        wkid,
                        shapeType,
                        definitionQuery = defQuery,
                        selectionCount,
                        featureCount,
                        isSelectable,
                        isEditable
                    };
                }).ToList();

                var tables = map.GetStandaloneTablesAsFlattenedList().Select(t => new
                {
                    name = t.Name,
                    uri = t.URI,
                    definitionQuery = t.DefinitionQuery
                }).ToList();

                var elevationSurfaces = map.GetElevationSurfaceLayers().Select(e => new
                {
                    name = e.Name,
                    uri = e.URI,
                    isVisible = e.IsVisible
                }).ToList();

                return JsonResult(new
                {
                    mapName = map.Name,
                    is3D = map.IsScene,
                    wkid = map.SpatialReference?.Wkid,
                    layerCount = layers.Count,
                    tableCount = tables.Count,
                    layers,
                    tables,
                    elevationSurfaces
                });
            });
        }

        private static Task<JsonObject> AddLayerAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var sourcePath = RequireString(args, "source_path");
                var customName = GetString(args, "layer_name");
                var groupName = GetString(args, "group_layer");
                var ext = System.IO.Path.GetExtension(sourcePath).ToLowerInvariant();
                var asTable = GetBool(args, "as_table", ext is ".csv" or ".dbf" or ".txt");

                var uri = new Uri(sourcePath, UriKind.RelativeOrAbsolute);

                if (asTable)
                {
                    var tblParams = new StandaloneTableCreationParams(uri);
                    if (!string.IsNullOrWhiteSpace(customName)) tblParams.Name = customName;
                    var tbl = StandaloneTableFactory.Instance.CreateStandaloneTable(tblParams, map);
                    return JsonResult(new { addedType = "StandaloneTable", name = tbl.Name, uri = tbl.URI, map = map.Name });
                }

                ILayerContainerEdit container = map;
                if (!string.IsNullOrWhiteSpace(groupName))
                {
                    container = FindLayer(map, groupName!) as GroupLayer
                                ?? throw new InvalidOperationException($"Target group layer '{groupName}' not found or is not a GroupLayer.");
                }

                var lyrParams = new LayerCreationParams(uri);
                if (!string.IsNullOrWhiteSpace(customName)) lyrParams.Name = customName;

                var layer = LayerFactory.Instance.CreateLayer<Layer>(lyrParams, container);
                return JsonResult(new
                {
                    addedType = layer.GetType().Name,
                    name = layer.Name,
                    uri = layer.URI,
                    group = groupName,
                    map = map.Name
                });
            });
        }

        private static Task<JsonObject> SetLayerVisibilityAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var layer = FindLayer(map, RequireString(args, "layer_name"));
                var visible = args["visible"]?.GetValue<bool>() ?? throw new ArgumentException("Missing 'visible'.");
                layer.SetVisibility(visible);
                return JsonResult(new { layer = layer.Name, visible = layer.IsVisible, map = map.Name });
            });
        }

        private static Task<JsonObject> SetLayerPropertiesAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var layer = FindLayer(map, RequireString(args, "layer_name"));

                if (args["visible"] != null)
                    layer.SetVisibility(GetBool(args, "visible"));

                if (GetDouble(args, "transparency") is double transp)
                    layer.SetTransparency(Math.Clamp(transp, 0.0, 100.0));

                if (GetDouble(args, "min_scale") is double minS)
                    layer.SetMinScale(minS);

                if (GetDouble(args, "max_scale") is double maxS)
                    layer.SetMaxScale(maxS);

                if (layer is FeatureLayer fl)
                {
                    if (args["definition_query"] != null)
                        fl.SetDefinitionQuery(GetString(args, "definition_query") ?? "");

                    if (args["selectable"] != null)
                        fl.SetSelectable(GetBool(args, "selectable", true));

                    if (args["editable"] != null)
                        fl.SetEditable(GetBool(args, "editable", true));
                }

                var newName = GetString(args, "new_name");
                if (!string.IsNullOrWhiteSpace(newName))
                    layer.SetName(newName!);

                return JsonResult(new
                {
                    layer = layer.Name,
                    isVisible = layer.IsVisible,
                    transparency = layer.Transparency,
                    minScale = layer.MinScale,
                    maxScale = layer.MaxScale,
                    definitionQuery = (layer as FeatureLayer)?.DefinitionQuery
                });
            });
        }

        private static Task<JsonObject> ManageTocAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var action = RequireString(args, "action").ToLowerInvariant();
                var index = GetInt(args, "index") ?? 0;

                switch (action)
                {
                    case "create_group":
                    {
                        var groupName = RequireString(args, "group_name");
                        var grp = LayerFactory.Instance.CreateGroupLayer(map, index, groupName);
                        return JsonResult(new { action, group = grp.Name, index });
                    }
                    case "move_to_index":
                    {
                        var layer = FindLayer(map, RequireString(args, "layer_name"));
                        map.MoveLayer(layer, index);
                        return JsonResult(new { action, layer = layer.Name, index });
                    }
                    case "move_to_group":
                    {
                        var layer = FindLayer(map, RequireString(args, "layer_name"));
                        var grp = FindLayer(map, RequireString(args, "group_name")) as GroupLayer
                                  ?? throw new InvalidOperationException("Target group_name is not a GroupLayer.");
                        grp.MoveLayer(layer, index);
                        return JsonResult(new { action, layer = layer.Name, group = grp.Name, index });
                    }
                    case "remove_layer":
                    {
                        var layer = FindLayer(map, RequireString(args, "layer_name"));
                        var removedName = layer.Name;
                        map.RemoveLayer(layer);
                        return JsonResult(new { action, removed = removedName });
                    }
                    case "remove_table":
                    {
                        var tbl = FindStandaloneTable(map, RequireString(args, "layer_name"));
                        var removedName = tbl.Name;
                        map.RemoveStandaloneTable(tbl);
                        return JsonResult(new { action, removed = removedName });
                    }
                    default:
                        throw new ArgumentException($"Unsupported TOC action '{action}'.");
                }
            });
        }

        private static Task<JsonObject> SetBasemapAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var bmStr = RequireString(args, "basemap").ToLowerInvariant();
                var bm = bmStr switch
                {
                    "imagery" or "satellite" => Basemap.Satellite,
                    "streets" => Basemap.Streets,
                    "darkgray" or "dark_gray" => Basemap.DarkGray,
                    "lightgray" or "light_gray" or "gray" => Basemap.Gray,
                    "oceans" => Basemap.Oceans,
                    "terrain" => Basemap.Terrain,
                    "nationalgeographic" => Basemap.NationalGeographic,
                    "openstreetmap" or "osm" => Basemap.OpenStreetMap,
                    "none" => Basemap.None,
                    _ => Basemap.Topographic
                };

                map.SetBasemapLayers(bm);
                return JsonResult(new { map = map.Name, basemap = bm.ToString() });
            });
        }
    }
}
