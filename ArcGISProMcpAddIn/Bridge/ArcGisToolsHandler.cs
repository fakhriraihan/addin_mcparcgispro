using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGISProMcpAddIn.Bridge.Modules;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge
{
    internal static class ArcGisToolsHandler
    {
        private static readonly IReadOnlyList<IToolModule> Modules = new IToolModule[]
        {
            new ProjectAndViewModule(),
            new NavigationAnd3DModule(),
            new LayerAndTocModule(),
            new SymbologyAndCimModule(),
            new DataAndEditingModule(),
            new GeoprocessingAndArcPyModule(),
            new LayoutAndCartographyModule(),
            new CatalogAndNotebookModule()
        };

        public static int ToolCount => GetAllDescriptors().Count;

        private static List<ToolDescriptor> GetAllDescriptors()
        {
            var list = Modules.SelectMany(m => m.GetTools()).ToList();

            list.Add(new ToolDescriptor(
                "arcgis_list_tool_categories",
                "Meta & Automation",
                "List all available ArcGIS Pro MCP tool categories and their tools to plan complex GIS workflows.",
                new Dictionary<string, object>
                {
                    ["category"] = Prop("string", "Optional category filter.")
                },
                Array.Empty<string>()));

            list.Add(new ToolDescriptor(
                "arcgis_batch_execute",
                "Meta & Automation",
                "Execute an ordered sequence of ArcGIS Pro MCP tool calls in one batch request (ideal for multi-step GIS, 3D, or cartographic layout pipelines).",
                new Dictionary<string, object>
                {
                    ["steps"] = ObjectArrayProp("Array of steps: each item has 'tool' (string), 'arguments' (object), and optional 'label' (string)."),
                    ["stop_on_error"] = Prop("boolean", "Stop immediately if any step fails (default true).")
                },
                new[] { "steps" }));

            return list;
        }

        public static List<object> GetToolDefinitions()
        {
            return GetAllDescriptors().Select(d => (object)new
            {
                name = d.Name,
                description = $"[{d.Category}] {d.Description}",
                inputSchema = new
                {
                    type = "object",
                    properties = d.Properties,
                    required = d.Required
                }
            }).ToList();
        }

        public static async Task<JsonObject> ExecuteToolAsync(string name, JsonObject args)
        {
            try
            {
                if (name == "arcgis_list_tool_categories")
                    return ExecuteListCategories(args);

                if (name == "arcgis_batch_execute")
                    return await ExecuteBatchAsync(args).ConfigureAwait(false);

                var module = Modules.FirstOrDefault(m => m.CanHandle(name));
                if (module == null)
                    return TextResult($"Unknown tool '{name}'. Call 'arcgis_list_tool_categories' to inspect available tools.", isError: true);

                return await module.ExecuteAsync(name, args).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return TextResult($"Error executing '{name}': {ex.Message}", isError: true);
            }
        }

        private static JsonObject ExecuteListCategories(JsonObject args)
        {
            var filter = GetString(args, "category");
            var grouped = GetAllDescriptors()
                .Where(d => string.IsNullOrWhiteSpace(filter) ||
                            d.Category.Contains(filter!, StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.Category)
                .Select(g => new
                {
                    category = g.Key,
                    count = g.Count(),
                    tools = g.Select(t => new { name = t.Name, description = t.Description }).ToList()
                })
                .ToList();

            return JsonResult(new
            {
                totalTools = GetAllDescriptors().Count,
                categories = grouped
            });
        }

        private static async Task<JsonObject> ExecuteBatchAsync(JsonObject args)
        {
            var steps = args["steps"] as JsonArray
                        ?? throw new ArgumentException("Missing 'steps' array.");
            var stopOnError = GetBool(args, "stop_on_error", defaultValue: true);

            var results = new List<object>();
            var anyError = false;

            for (int i = 0; i < steps.Count; i++)
            {
                var stepObj = steps[i] as JsonObject
                              ?? throw new ArgumentException($"Step {i} is not a JSON object.");
                var toolName = GetString(stepObj, "tool") ?? GetString(stepObj, "name")
                               ?? throw new ArgumentException($"Step {i} is missing 'tool'.");
                if (toolName == "arcgis_batch_execute")
                    throw new InvalidOperationException("Nested 'arcgis_batch_execute' is not allowed.");

                var label = GetString(stepObj, "label") ?? $"step_{i + 1}";
                var stepArgs = stepObj["arguments"] as JsonObject ?? new JsonObject();

                var res = await ExecuteToolAsync(toolName, stepArgs).ConfigureAwait(false);
                var isErr = res["isError"]?.GetValue<bool>() ?? false;
                var firstText = (res["content"] as JsonArray)?.FirstOrDefault()?["text"]?.GetValue<string>() ?? "";

                results.Add(new
                {
                    index = i + 1,
                    label,
                    tool = toolName,
                    isError = isErr,
                    output = firstText
                });

                if (isErr)
                {
                    anyError = true;
                    if (stopOnError) break;
                }
            }

            return JsonResult(new
            {
                completedSteps = results.Count,
                totalSteps = steps.Count,
                hasErrors = anyError,
                results
            }, isError: anyError && stopOnError);
        }

        public static List<object> GetResourceDefinitions()
        {
            return new List<object>
            {
                new { uri = "arcgis://project/info", name = "Active Project Summary", mimeType = "application/json", description = "Current ArcGIS Pro project metadata, maps, scenes, layouts, styles, and geodatabases." },
                new { uri = "arcgis://map/active/layers", name = "Active Map Layer Tree", mimeType = "application/json", description = "All layers, group layers, and standalone tables in the active Map or 3D Scene." },
                new { uri = "arcgis://map/active/camera", name = "Active Map Extent & 3D Camera", mimeType = "application/json", description = "Current map extent, scale, CRS WKID, and 3D camera heading/pitch/z." },
                new { uri = "arcgis://layouts/list", name = "Project Layouts & Elements", mimeType = "application/json", description = "All layouts in the project and their cartographic elements." },
                new { uri = "arcgis://guide/capabilities", name = "ArcGIS Pro MCP Reference Guide", mimeType = "text/markdown", description = "Cheat-sheet for toolboxes (Analysis, 3D, Spatial, Geostatistics), CIM JSON patching, ArcPy in-process scripts, and mm layout design." }
            };
        }

        public static async Task<JsonObject> ReadResourceAsync(string uri)
        {
            string mime = "application/json";
            string text;

            switch (uri)
            {
                case "arcgis://project/info":
                    text = ExtractFirstText(await ExecuteToolAsync("arcgis_get_project_info", new JsonObject()).ConfigureAwait(false));
                    break;
                case "arcgis://map/active/layers":
                    text = ExtractFirstText(await ExecuteToolAsync("arcgis_list_layers", new JsonObject()).ConfigureAwait(false));
                    break;
                case "arcgis://map/active/camera":
                    text = ExtractFirstText(await ExecuteToolAsync("arcgis_get_camera", new JsonObject()).ConfigureAwait(false));
                    break;
                case "arcgis://layouts/list":
                    text = ExtractFirstText(await ExecuteToolAsync("arcgis_list_layout_elements", new JsonObject()).ConfigureAwait(false));
                    break;
                case "arcgis://guide/capabilities":
                    mime = "text/markdown";
                    text = BuildCapabilitiesGuideMarkdown();
                    break;
                default:
                    throw new ArgumentException($"Unknown resource URI: {uri}");
            }

            return new JsonObject
            {
                ["contents"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["uri"] = uri,
                        ["mimeType"] = mime,
                        ["text"] = text
                    }
                }
            };
        }

        public static List<object> GetPromptDefinitions()
        {
            return new List<object>
            {
                new
                {
                    name = "make_publication_layout",
                    description = "Design a complete publication-grade cartographic map layout (neatline, map frame, title block, legend, north arrow, scale bar, visual QA screenshot, and PDF export).",
                    arguments = new object[]
                    {
                        new { name = "title", description = "Map title shown on the layout.", required = true },
                        new { name = "paper_size", description = "A4 or A3 (default A4).", required = false },
                        new { name = "orientation", description = "LANDSCAPE or PORTRAIT (default LANDSCAPE).", required = false },
                        new { name = "output_pdf", description = "Target PDF output path.", required = false }
                    }
                },
                new
                {
                    name = "spatial_and_3d_analysis",
                    description = "Run an end-to-end spatial, 3D, or geostatistical analysis workflow with GP parameter introspection, environment CRS/mask control, symbology, and validation.",
                    arguments = new object[]
                    {
                        new { name = "goal", description = "Analysis objective (e.g. flood buffer, 3D viewshed, kriging interpolation).", required = true }
                    }
                },
                new
                {
                    name = "3d_scene_extrusion",
                    description = "Convert or visualize building/parcel/terrain data in a 3D Local/Global Scene with attribute-driven extrusion and tilted 3D camera export.",
                    arguments = new object[]
                    {
                        new { name = "layer_name", description = "Feature layer to extrude in 3D.", required = true },
                        new { name = "height_expression", description = "Arcade/SQL height expression, e.g. '[FLOORS] * 3.5'.", required = true }
                    }
                }
            };
        }

        public static JsonObject GetPromptContent(string name, JsonObject args)
        {
            string promptText = name switch
            {
                "make_publication_layout" =>
                    $"Create a publication-ready cartographic layout in ArcGIS Pro.\n" +
                    $"Title: {GetString(args, "title", "PETA TEMATIK")}\n" +
                    $"Paper: {GetString(args, "paper_size", "A4")} {GetString(args, "orientation", "LANDSCAPE")}\n" +
                    $"Output PDF: {GetString(args, "output_pdf", "C:\\temp\\layout_output.pdf")}\n\n" +
                    "Follow these steps:\n" +
                    "1. Call `arcgis_list_layers` and `arcgis_describe_dataset` to inspect the active map layers and fields.\n" +
                    "2. Style key layers with `arcgis_set_symbology` and `arcgis_set_labels` if needed.\n" +
                    "3. Call `arcgis_create_layout` with the requested paper size and orientation.\n" +
                    "4. Use `arcgis_batch_execute` with `arcgis_add_layout_element` to add:\n" +
                    "   - Outer neatline (`rectangle` with transparent fill and dark border)\n" +
                    "   - Main `map_frame` occupying ~70% width on the left\n" +
                    "   - Sidebar panel `rectangle`, bold `text` title, subtitle/CRS metadata, `north_arrow`, `scale_bar`, and `legend` on the right\n" +
                    "5. Call `arcgis_capture_view_screenshot` (`return_base64: true`) to visually inspect the layout for overlapping text or clipped legends, adjusting with `arcgis_modify_layout_element` if needed.\n" +
                    "6. Export final output via `arcgis_export_layout`.",

                "spatial_and_3d_analysis" =>
                    $"Execute the following GIS analysis goal in ArcGIS Pro: {GetString(args, "goal", "Spatial Analysis")}\n\n" +
                    "Workflow:\n" +
                    "1. Inspect open project, default geodatabase, CRS, and layers (`arcgis_get_project_info`, `arcgis_list_layers`, `arcgis_describe_dataset`).\n" +
                    "2. If using Geoprocessing (Analysis, 3D Analyst `3d.*`, Spatial Analyst `sa.*`, Geostatistics `ga.*`, Network `na.*`), call `arcgis_search_gp_tools` and `arcgis_inspect_gp_tool` first to verify exact parameter order and types.\n" +
                    "3. Run `arcgis_run_geoprocessing` with explicit `environments` (`overwriteOutput: true`, `workspace`, `outputCoordinateSystem` if needed) — or use `arcgis_execute_arcpy` for multi-step raster algebra / `arcpy.mp` / numpy / pandas logic.\n" +
                    "4. Verify output feature count / statistics with `arcgis_query_features`, apply thematic symbology (`arcgis_set_symbology`), and capture a preview (`arcgis_capture_view_screenshot`).",

                "3d_scene_extrusion" =>
                    $"Create a 3D extruded visualization for layer '{GetString(args, "layer_name", "Buildings")}' using height expression `{GetString(args, "height_expression", "30")}`.\n\n" +
                    "Workflow:\n" +
                    "1. Ensure a 3D Scene is active (or create one via `arcgis_create_map_or_scene` with `map_type: 'LocalScene'` and copy/add the layer).\n" +
                    "2. Call `arcgis_configure_3d_layer` to enable `BaseHeight` extrusion with the height expression.\n" +
                    "3. Apply thematic color symbology via `arcgis_set_symbology`.\n" +
                    "4. Zoom to the layer (`arcgis_zoom_to_extent`), then tilt the 3D camera (`arcgis_set_camera` with `pitch: -55`, `heading: 35`).\n" +
                    "5. Capture a visual preview via `arcgis_capture_view_screenshot`.",

                _ => throw new ArgumentException($"Unknown prompt: {name}")
            };

            return new JsonObject
            {
                ["description"] = $"Workflow prompt: {name}",
                ["messages"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = promptText
                        }
                    }
                }
            };
        }

        private static string ExtractFirstText(JsonObject mcpResult)
        {
            return (mcpResult["content"] as JsonArray)?.FirstOrDefault()?["text"]?.GetValue<string>() ?? "{}";
        }

        private static string BuildCapabilitiesGuideMarkdown()
        {
            return """
                # ArcGIS Pro MCP v2.0 — Complete Capability Guide

                ## 1. Geoprocessing Toolboxes (`arcgis_run_geoprocessing`, `arcgis_search_gp_tools`, `arcgis_inspect_gp_tool`)
                - **Analysis (`analysis.*`)**: `Buffer`, `Clip`, `Intersect`, `Union`, `SpatialJoin`, `Near`, `SummarizeWithin`, `ThiessenPolygons`
                - **Data Management (`management.*`)**: `Project`, `ProjectRaster`, `Dissolve`, `Merge`, `AddField`, `CalculateField`, `CreateFeatureclass`, `MakeXYEventLayer`, `AddJoin`, `ExportFeatures`
                - **3D Analyst (`3d.*`)**: `Viewshed`, `LineOfSight`, `AddSurfaceInformation`, `InterpolateShape`, `CreateTin`, `TinRaster`, `ExtrudeBetween`, `SunShadowVolume`
                - **Spatial Analyst (`sa.*`)**: `Slope`, `Aspect`, `Hillshade`, `Viewshed2`, `Watershed`, `FlowDirection`, `FlowAccumulation`, `ZonalStatisticsAsTable`, `ExtractByMask`, `EuclideanDistance`, `KernelDensity`, `WeightedOverlay`
                - **Geostatistical Analyst (`ga.*`)**: `IDW`, `EmpiricalBayesianKriging`, `EBKRegressionPrediction`, `GlobalPolynomialInterpolation`, `RadialBasisFunctions`, `GALayerToRasters`, `CrossValidation`
                - **Image Analyst (`ia.*`) / Conversion (`conversion.*`) / Cartography (`cartography.*`) / Network Analyst (`na.*`) / Space Time (`stpm.*`)**

                Always call `arcgis_inspect_gp_tool` when unsure of exact parameter order.

                ## 2. Live In-Process ArcPy (`arcgis_execute_arcpy`)
                - `mode: "in_process"` runs inside `ArcGISPro.exe` via an auto-generated Python Toolbox, so `aprx = arcpy.mp.ArcGISProject("CURRENT")` accesses unsaved active maps, layers, tables, charts, and layouts directly!
                - Assign any JSON-serializable data to `result = ...` or `print(...)` to return structured output.

                ## 3. Direct CIM Engine (`arcgis_get_cim`, `arcgis_set_cim`)
                - Inspect or patch raw Cartographic Information Model (`CIMBaseLayer`, `CIMMap`, `CIMLayout`) JSON for advanced properties (heatmaps, blend modes, bivariate symbology, raster stretch colorizers, chart frames, custom 3D materials, time properties).

                ## 4. Layout Millimeter Coordinate System (Origin = Bottom-Left `(0, 0)`)
                - **A4 Landscape**: `297 x 210 mm` | **A4 Portrait**: `210 x 297 mm`
                - **A3 Landscape**: `420 x 297 mm` | **A3 Portrait**: `297 x 420 mm`
                - Use `arcgis_capture_view_screenshot` (`return_base64: true`) after building a layout to visually verify element alignment!
                """;
        }
    }
}
