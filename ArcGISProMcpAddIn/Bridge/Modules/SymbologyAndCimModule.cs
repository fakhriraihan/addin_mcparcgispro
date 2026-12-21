using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGIS.Core.CIM;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class SymbologyAndCimModule : IToolModule
    {
        public string Category => "Visualization, Symbology, Labels & CIM";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_set_symbology", "Visualization, Symbology, Labels & CIM",
                "Apply thematic or single-symbol cartographic rendering to a FeatureLayer: single symbol (custom hex fill/stroke/size), unique_values (categorical fields + color ramp), graduated_colors (choropleth classification), or graduated_symbols (proportional class breaks).",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Target FeatureLayer name."),
                    ["renderer_type"] = EnumProp("Symbology renderer mode.", "single", "unique_values", "graduated_colors", "graduated_symbols"),
                    ["field"] = Prop("string", "Attribute field name (required for unique_values, graduated_colors, graduated_symbols)."),
                    ["second_field"] = Prop("string", "Optional second grouping field for unique_values."),
                    ["normalization_field"] = Prop("string", "Optional normalization denominator field for graduated renderers."),
                    ["classification_method"] = EnumProp("Classification method for graduated renderers (default NaturalBreaks).", "NaturalBreaks", "Quantile", "EqualInterval", "StandardDeviation", "GeometricalInterval"),
                    ["class_count"] = Prop("integer", "Number of classes for graduated renderers (default 5)."),
                    ["color_ramp"] = Prop("string", "Optional color ramp search keyword from project styles, e.g. 'Viridis', 'Blues', 'YlOrRd', 'Red-Yellow-Green', 'Spectral'."),
                    ["color"] = Prop("string", "Fill/marker/line color in '#RRGGBB' or name (for single symbol, default '#007ACC')."),
                    ["outline_color"] = Prop("string", "Polygon outline color in '#RRGGBB' (default '#333333')."),
                    ["size"] = Prop("number", "Point marker size or line/outline width in points (default 6 for point, 1.5 for line, 0.8 for polygon outline)."),
                    ["min_symbol_size"] = Prop("number", "Minimum symbol size for graduated_symbols (default 4)."),
                    ["max_symbol_size"] = Prop("number", "Maximum symbol size for graduated_symbols (default 24)."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "layer_name", "renderer_type" }),

            new("arcgis_set_labels", "Visualization, Symbology, Labels & CIM",
                "Enable, disable, or style dynamic labels on a FeatureLayer using Arcade/SQL expressions, custom fonts, colors, halos, and WHERE filters.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Target FeatureLayer name."),
                    ["visible"] = Prop("boolean", "Show or hide labels on the layer (default true)."),
                    ["expression"] = Prop("string", "Arcade label expression, e.g. '$feature.NAME' or '$feature.KABUPATEN + TextFormatting.NewLine + Round($feature.LUAS, 1) + \" ha\"'."),
                    ["field"] = Prop("string", "Convenience alternative to 'expression': simple field name to label (converted to '$feature.<field>')."),
                    ["where_clause"] = Prop("string", "Optional SQL filter so only matching features are labeled."),
                    ["font_family"] = Prop("string", "Font family name (default 'Segoe UI')."),
                    ["font_size"] = Prop("number", "Font size in points (default 9)."),
                    ["font_style"] = EnumProp("Font style (default Regular).", "Regular", "Bold", "Italic"),
                    ["color"] = Prop("string", "Label text color '#RRGGBB' (default '#111111')."),
                    ["halo_color"] = Prop("string", "Optional halo outline color '#RRGGBB' (e.g. '#FFFFFF' for white halo buffer)."),
                    ["halo_size"] = Prop("number", "Halo width in points (default 1.5 when halo_color is specified)."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "layer_name" }),

            new("arcgis_get_cim", "Visualization, Symbology, Labels & CIM",
                "Inspect the raw Cartographic Information Model (CIM) JSON definition of any Layer, Map/Scene, or Layout. Unlocks inspection of every internal ArcGIS Pro property (renderers, raster colorizers, heatmaps, blend modes, time, charts, 3D materials).",
                new Dictionary<string, object>
                {
                    ["target_type"] = EnumProp("CIM target object type.", "layer", "map", "layout"),
                    ["name"] = Prop("string", "Layer name (when target_type='layer'), Map name (optional), or Layout name (optional)."),
                    ["map_name"] = Prop("string", "Optional parent Map/Scene name when target_type='layer'."),
                    ["json_pointer"] = Prop("string", "Optional top-level property name to extract (e.g. 'renderer', 'labelClasses', 'extrusion', 'colorizer') to reduce token usage.")
                }, new[] { "target_type" }),

            new("arcgis_set_cim", "Visualization, Symbology, Labels & CIM",
                "Modify any Layer, Map/Scene, or Layout by applying either a partial CIM JSON deep-merge patch or a full CIM JSON definition. Allows configuring ANY advanced ArcGIS Pro feature (heatmaps, blend modes, bivariate symbology, raster stretch, elevation surfaces, etc.).",
                new Dictionary<string, object>
                {
                    ["target_type"] = EnumProp("CIM target object type.", "layer", "map", "layout"),
                    ["name"] = Prop("string", "Layer name (when target_type='layer'), Map name (optional), or Layout name (optional)."),
                    ["map_name"] = Prop("string", "Optional parent Map/Scene name when target_type='layer'."),
                    ["cim_patch"] = ObjectProp("Partial JSON object deep-merged into the existing CIM JSON definition (recommended)."),
                    ["full_cim_json"] = Prop("string", "Complete replacement CIM JSON string (alternative to cim_patch).")
                }, new[] { "target_type" })
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_set_symbology" => SetSymbologyAsync(args),
                "arcgis_set_labels" => SetLabelsAsync(args),
                "arcgis_get_cim" => GetCimAsync(args),
                "arcgis_set_cim" => SetCimAsync(args),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static Task<JsonObject> SetSymbologyAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var fl = FindFeatureLayer(map, RequireString(args, "layer_name"));
                var rendererType = RequireString(args, "renderer_type").ToLowerInvariant();
                var rampName = GetString(args, "color_ramp");
                var colorRamp = ResolveColorRamp(rampName);

                CIMFeatureRenderer renderer;
                switch (rendererType)
                {
                    case "single":
                    {
                        var mainColor = ParseColor(GetString(args, "color") ?? "#007ACC");
                        var outlineColor = ParseColor(GetString(args, "outline_color") ?? "#333333");
                        var size = GetDouble(args, "size");

                        CIMSymbol symbol = fl.ShapeType switch
                        {
                            esriGeometryType.esriGeometryPoint or esriGeometryType.esriGeometryMultipoint =>
                                SymbolFactory.Instance.ConstructPointSymbol(mainColor, size ?? 7.0, SimpleMarkerStyle.Circle),
                            esriGeometryType.esriGeometryPolyline =>
                                SymbolFactory.Instance.ConstructLineSymbol(mainColor, size ?? 1.8, SimpleLineStyle.Solid),
                            _ =>
                                SymbolFactory.Instance.ConstructPolygonSymbol(
                                    mainColor,
                                    SimpleFillStyle.Solid,
                                    SymbolFactory.Instance.ConstructStroke(outlineColor, size ?? 0.8, SimpleLineStyle.Solid))
                        };

                        var simpleDef = new SimpleRendererDefinition
                        {
                            SymbolTemplate = symbol.MakeSymbolReference()
                        };
                        renderer = fl.CreateRenderer(simpleDef);
                        break;
                    }

                    case "unique_values":
                    {
                        var field = RequireString(args, "field");
                        var fields = new List<string> { field };
                        var secondField = GetString(args, "second_field");
                        if (!string.IsNullOrWhiteSpace(secondField))
                            fields.Add(secondField!);

                        var uvDef = new UniqueValueRendererDefinition
                        {
                            ValueFields = fields,
                            ColorRamp = colorRamp
                        };
                        renderer = fl.CreateRenderer(uvDef);
                        break;
                    }

                    case "graduated_colors":
                    {
                        var field = RequireString(args, "field");
                        var method = ParseClassificationMethod(GetString(args, "classification_method"));
                        var classes = GetInt(args, "class_count") ?? 5;

                        var gcDef = new GraduatedColorsRendererDefinition
                        {
                            ClassificationField = field,
                            ClassificationMethod = method,
                            BreakCount = Math.Clamp(classes, 2, 32),
                            ColorRamp = colorRamp
                        };
                        var normField = GetString(args, "normalization_field");
                        if (!string.IsNullOrWhiteSpace(normField))
                            gcDef.NormalizationField = normField;

                        renderer = fl.CreateRenderer(gcDef);
                        break;
                    }

                    case "graduated_symbols":
                    {
                        var field = RequireString(args, "field");
                        var method = ParseClassificationMethod(GetString(args, "classification_method"));
                        var classes = GetInt(args, "class_count") ?? 5;

                        var gsDef = new GraduatedSymbolsRendererDefinition
                        {
                            ClassificationField = field,
                            ClassificationMethod = method,
                            BreakCount = Math.Clamp(classes, 2, 32),
                            MinimumSymbolSize = GetDouble(args, "min_symbol_size") ?? 4.0,
                            MaximumSymbolSize = GetDouble(args, "max_symbol_size") ?? 24.0,
                            ColorRamp = colorRamp
                        };
                        var normField = GetString(args, "normalization_field");
                        if (!string.IsNullOrWhiteSpace(normField))
                            gsDef.NormalizationField = normField;

                        renderer = fl.CreateRenderer(gsDef);
                        break;
                    }

                    default:
                        throw new ArgumentException($"Unsupported renderer_type '{rendererType}'.");
                }

                fl.SetRenderer(renderer);

                return JsonResult(new
                {
                    layer = fl.Name,
                    rendererType,
                    appliedCimRenderer = renderer.GetType().Name,
                    colorRampUsed = rampName
                });
            });
        }

        private static Task<JsonObject> SetLabelsAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var fl = FindFeatureLayer(map, RequireString(args, "layer_name"));
                var visible = GetBool(args, "visible", defaultValue: true);

                var cimLayer = fl.GetDefinition() as CIMFeatureLayer
                               ?? throw new InvalidOperationException($"Layer '{fl.Name}' does not have a CIMFeatureLayer definition.");

                var classes = cimLayer.LabelClasses?.ToList() ?? new List<CIMLabelClass>();
                var lc = classes.FirstOrDefault();
                if (lc == null)
                {
                    lc = new CIMLabelClass { Name = "Default" };
                    classes.Add(lc);
                }

                var expr = GetString(args, "expression");
                var simpleField = GetString(args, "field");
                if (!string.IsNullOrWhiteSpace(expr))
                {
                    lc.ExpressionEngine = LabelExpressionEngine.Arcade;
                    lc.Expression = expr;
                }
                else if (!string.IsNullOrWhiteSpace(simpleField))
                {
                    lc.ExpressionEngine = LabelExpressionEngine.Arcade;
                    lc.Expression = $"$feature.{simpleField}";
                }

                if (args["where_clause"] != null)
                    lc.WhereClause = GetString(args, "where_clause") ?? "";

                var fontFamily = GetString(args, "font_family") ?? "Segoe UI";
                var fontSize = GetDouble(args, "font_size") ?? 9.0;
                var fontStyle = GetString(args, "font_style") ?? "Regular";
                var textColor = ParseColor(GetString(args, "color") ?? "#111111");

                var textSym = SymbolFactory.Instance.ConstructTextSymbol(textColor, fontSize, fontFamily, fontStyle);

                var haloColorSpec = GetString(args, "halo_color");
                if (!string.IsNullOrWhiteSpace(haloColorSpec))
                {
                    var haloColor = ParseColor(haloColorSpec);
                    textSym.HaloSize = GetDouble(args, "halo_size") ?? 1.5;
                    textSym.HaloSymbol = SymbolFactory.Instance.ConstructPolygonSymbol(haloColor, SimpleFillStyle.Solid);
                }

                lc.TextSymbol = textSym.MakeSymbolReference();
                lc.Visibility = visible;
                cimLayer.LabelClasses = classes.ToArray();

                fl.SetDefinition(cimLayer);
                fl.SetLabelVisibility(visible);

                return JsonResult(new
                {
                    layer = fl.Name,
                    labelsVisible = fl.IsLabelVisible,
                    expression = lc.Expression,
                    whereClause = lc.WhereClause,
                    fontFamily,
                    fontSize
                });
            });
        }

        private static Task<JsonObject> GetCimAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var targetType = RequireString(args, "target_type").ToLowerInvariant();
                var name = GetString(args, "name");
                var pointer = GetString(args, "json_pointer");

                string rawJson = targetType switch
                {
                    "layer" => FindLayer(ResolveMap(GetString(args, "map_name")),
                               name ?? throw new ArgumentException("Parameter 'name' (layer name) is required when target_type='layer'."))
                               .GetDefinition().ToJson(),
                    "map" => ResolveMap(name).GetDefinition().ToJson(),
                    "layout" => ResolveLayout(name).GetDefinition().ToJson(),
                    _ => throw new ArgumentException($"Unsupported target_type '{targetType}'.")
                };

                if (!string.IsNullOrWhiteSpace(pointer))
                {
                    var root = JsonNode.Parse(rawJson)?.AsObject();
                    var sub = root?[pointer!];
                    return TextResult(sub != null ? sub.ToJsonString(IndentedJson) : "null");
                }

                return TextResult(rawJson);
            });
        }

        private static Task<JsonObject> SetCimAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var targetType = RequireString(args, "target_type").ToLowerInvariant();
                var name = GetString(args, "name");
                var patch = args["cim_patch"] as JsonObject;
                var fullJson = GetString(args, "full_cim_json");

                if (patch == null && string.IsNullOrWhiteSpace(fullJson))
                    throw new ArgumentException("Provide either 'cim_patch' (partial JSON object) or 'full_cim_json' (complete CIM JSON string).");

                string MergeOrReplace(string currentJson)
                {
                    if (!string.IsNullOrWhiteSpace(fullJson))
                        return fullJson!;

                    var currentObj = JsonNode.Parse(currentJson)?.AsObject()
                                     ?? throw new InvalidOperationException("Failed to parse existing CIM JSON.");
                    DeepMergeJson(currentObj, patch!);
                    return currentObj.ToJsonString();
                }

                switch (targetType)
                {
                    case "layer":
                    {
                        var map = ResolveMap(GetString(args, "map_name"));
                        var layer = FindLayer(map, name ?? throw new ArgumentException("Missing layer 'name'."));
                        var finalJson = MergeOrReplace(layer.GetDefinition().ToJson());
                        var updated = (CIMBaseLayer)CIMObject.FromJson(finalJson);
                        layer.SetDefinition(updated);
                        return JsonResult(new { updated = "layer", name = layer.Name, cimType = updated.GetType().Name });
                    }
                    case "map":
                    {
                        var map = ResolveMap(name);
                        var finalJson = MergeOrReplace(map.GetDefinition().ToJson());
                        var updated = (CIMMap)CIMObject.FromJson(finalJson);
                        map.SetDefinition(updated);
                        return JsonResult(new { updated = "map", name = map.Name });
                    }
                    case "layout":
                    {
                        var layout = ResolveLayout(name);
                        var finalJson = MergeOrReplace(layout.GetDefinition().ToJson());
                        var updated = (CIMLayout)CIMObject.FromJson(finalJson);
                        layout.SetDefinition(updated);
                        return JsonResult(new { updated = "layout", name = layout.Name });
                    }
                    default:
                        throw new ArgumentException($"Unsupported target_type '{targetType}'.");
                }
            });
        }

        private static ClassificationMethod ParseClassificationMethod(string? method)
        {
            return (method ?? "NaturalBreaks").ToLowerInvariant() switch
            {
                "quantile" => ClassificationMethod.Quantile,
                "equalinterval" or "equal_interval" => ClassificationMethod.EqualInterval,
                "standarddeviation" or "std_dev" => ClassificationMethod.StandardDeviation,
                "geometricalinterval" or "geometric" => ClassificationMethod.GeometricalInterval,
                _ => ClassificationMethod.NaturalBreaks
            };
        }

        private static CIMColorRamp? ResolveColorRamp(string? searchKeyword)
        {
            var styles = Project.Current?.GetItems<StyleProjectItem>().ToList();
            if (styles == null || styles.Count == 0) return null;

            var colorStyle = styles.FirstOrDefault(s => s.Name.Contains("Color", StringComparison.OrdinalIgnoreCase))
                             ?? styles.First();

            var query = string.IsNullOrWhiteSpace(searchKeyword) ? "" : searchKeyword!;
            var matches = StyleHelper.SearchColorRamps(colorStyle, query);
            if ((matches == null || matches.Count == 0) && !string.IsNullOrWhiteSpace(query))
            {
                matches = StyleHelper.SearchColorRamps(colorStyle, "");
            }

            return matches?.FirstOrDefault()?.ColorRamp;
        }
    }
}
