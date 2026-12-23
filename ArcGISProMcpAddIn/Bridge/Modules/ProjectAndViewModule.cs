using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGIS.Core.CIM;
using ArcGIS.Desktop.Catalog;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Layouts;
using ArcGIS.Desktop.Mapping;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class ProjectAndViewModule : IToolModule
    {
        public string Category => "Project & View Management";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_get_project_info", "Project & View Management",
                "Get comprehensive metadata for the active ArcGIS Pro project: path, default GDB, maps, 3D scenes, layouts, styles, geodatabases, active view, and unsaved edit state.",
                new Dictionary<string, object>(), Array.Empty<string>()),

            new("arcgis_manage_project", "Project & View Management",
                "Create, open, save, or save-as an ArcGIS Pro project (.aprx).",
                new Dictionary<string, object>
                {
                    ["action"] = EnumProp("Project action to perform.", "save", "save_as", "open", "create"),
                    ["path"] = Prop("string", "Target .aprx path (for open/save_as) or parent folder path (for create)."),
                    ["name"] = Prop("string", "Project name when action is 'create'.")
                }, new[] { "action" }),

            new("arcgis_create_map_or_scene", "Project & View Management",
                "Create a new 2D Map, 3D Global Scene, or 3D Local Scene with an optional basemap and open its view pane.",
                new Dictionary<string, object>
                {
                    ["name"] = Prop("string", "Name of the new Map or 3D Scene."),
                    ["view_type"] = EnumProp("Type of view to create (default Map2D).", "Map2D", "GlobalScene3D", "LocalScene3D"),
                    ["basemap"] = EnumProp("Initial basemap (default Topographic).", "Topographic", "Imagery", "Streets", "DarkGray", "LightGray", "Oceans", "Terrain", "OpenStreetMap", "None"),
                    ["open_pane"] = Prop("boolean", "Open and activate the newly created map/scene pane (default true).")
                }, new[] { "name" }),

            new("arcgis_activate_view", "Project & View Management",
                "Open or focus a specific Map, 3D Scene, or Layout pane by name.",
                new Dictionary<string, object>
                {
                    ["name"] = Prop("string", "Name of the Map, Scene, or Layout to activate."),
                    ["target_type"] = EnumProp("Target item type (default auto).", "auto", "map", "layout")
                }, new[] { "name" }),

            new("arcgis_capture_view_screenshot", "Project & View Management",
                "Capture a PNG screenshot of the active Map, 3D Scene, or Layout view (optionally returning multimodal base64 image content so the AI can visually inspect cartography, symbology, and layout alignment).",
                new Dictionary<string, object>
                {
                    ["target"] = EnumProp("Which view to capture (default active).", "active", "map", "layout"),
                    ["name"] = Prop("string", "Optional specific Map or Layout name."),
                    ["output_path"] = Prop("string", "Optional PNG file path (defaults to temp folder)."),
                    ["width"] = Prop("integer", "Width in pixels for map capture (default 1440)."),
                    ["height"] = Prop("integer", "Height in pixels for map capture (default 900)."),
                    ["resolution"] = Prop("integer", "DPI resolution (default 150)."),
                    ["return_base64"] = Prop("boolean", "Return inline MCP image content for multimodal visual inspection (default true).")
                }, Array.Empty<string>())
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_get_project_info" => GetProjectInfoAsync(),
                "arcgis_manage_project" => ManageProjectAsync(args),
                "arcgis_create_map_or_scene" => CreateMapOrSceneAsync(args),
                "arcgis_activate_view" => ActivateViewAsync(args),
                "arcgis_capture_view_screenshot" => CaptureScreenshotAsync(args),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static Task<JsonObject> GetProjectInfoAsync()
        {
            return QueuedTask.Run(() =>
            {
                var proj = Project.Current ?? throw new InvalidOperationException("No ArcGIS Pro project is currently open.");

                var maps = proj.GetItems<MapProjectItem>().Select(m =>
                {
                    var map = m.GetMap();
                    return new
                    {
                        name = m.Name,
                        mapType = map.MapType.ToString(),
                        viewingMode = map.DefaultViewingMode.ToString(),
                        is3D = map.IsScene,
                        wkid = map.SpatialReference?.Wkid,
                        crsName = map.SpatialReference?.Name,
                        layerCount = map.GetLayersAsFlattenedList().Count
                    };
                }).ToList();

                var layouts = proj.GetItems<LayoutProjectItem>().Select(l =>
                {
                    var lyt = l.GetLayout();
                    var page = lyt.GetPage();
                    return new
                    {
                        name = l.Name,
                        width = page.Width,
                        height = page.Height,
                        units = page.Units.Name,
                        elementCount = lyt.GetElements().Count
                    };
                }).ToList();

                var styles = proj.GetItems<StyleProjectItem>().Select(s => s.Name).ToList();
                var gdbs = proj.GetItems<GDBProjectItem>().Select(g => new { name = g.Name, path = g.Path }).ToList();

                return JsonResult(new
                {
                    name = proj.Name,
                    uri = proj.URI,
                    homeFolderPath = proj.HomeFolderPath,
                    defaultGeodatabasePath = proj.DefaultGeodatabasePath,
                    isDirty = proj.IsDirty,
                    hasUnsavedFeatureEdits = proj.HasEdits,
                    activeMapView = MapView.Active?.Map?.Name,
                    activeLayoutView = LayoutView.Active?.Layout?.Name,
                    maps,
                    layouts,
                    geodatabases = gdbs,
                    styles
                });
            });
        }

        private static async Task<JsonObject> ManageProjectAsync(JsonObject args)
        {
            var action = RequireString(args, "action").ToLowerInvariant();
            switch (action)
            {
                case "save":
                {
                    var proj = Project.Current ?? throw new InvalidOperationException("No open project to save.");
                    var ok = await proj.SaveAsync().ConfigureAwait(false);
                    return JsonResult(new { action = "save", success = ok, uri = proj.URI });
                }
                case "save_as":
                {
                    var proj = Project.Current ?? throw new InvalidOperationException("No open project.");
                    var path = RequireString(args, "path");
                    var ok = await proj.SaveAsAsync(path).ConfigureAwait(false);
                    return JsonResult(new { action = "save_as", success = ok, uri = proj.URI });
                }
                case "open":
                {
                    var path = RequireString(args, "path");
                    var ok = await Project.OpenAsync(path).ConfigureAwait(false);
                    return JsonResult(new { action = "open", success = ok, path });
                }
                case "create":
                {
                    var name = RequireString(args, "name");
                    var folder = GetString(args, "path") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ArcGIS", "Projects");
                    Directory.CreateDirectory(folder);
                    var settings = new CreateProjectSettings
                    {
                        Name = name,
                        LocationPath = folder
                    };
                    var proj = await Project.CreateAsync(settings).ConfigureAwait(false);
                    return JsonResult(new { action = "create", success = proj != null, name = proj?.Name, uri = proj?.URI });
                }
                default:
                    throw new ArgumentException($"Unsupported project action '{action}'.");
            }
        }

        private static async Task<JsonObject> CreateMapOrSceneAsync(JsonObject args)
        {
            var name = RequireString(args, "name");
            var viewType = (GetString(args, "view_type") ?? "Map2D").ToLowerInvariant();
            var basemapStr = (GetString(args, "basemap") ?? "Topographic").ToLowerInvariant();
            var openPane = GetBool(args, "open_pane", defaultValue: true);

            var (mapType, viewingMode) = viewType switch
            {
                "globalscene3d" or "global" or "globalscene" => (MapType.Scene, MapViewingMode.SceneGlobal),
                "localscene3d" or "local" or "localscene" => (MapType.Scene, MapViewingMode.SceneLocal),
                _ => (MapType.Map, MapViewingMode.Map)
            };

            var basemap = basemapStr switch
            {
                "imagery" or "satellite" => Basemap.Satellite,
                "streets" => Basemap.Streets,
                "darkgray" => Basemap.DarkGray,
                "lightgray" or "gray" => Basemap.Gray,
                "oceans" => Basemap.Oceans,
                "terrain" => Basemap.Terrain,
                "openstreetmap" or "osm" => Basemap.OpenStreetMap,
                "none" => Basemap.None,
                _ => Basemap.Topographic
            };

            var map = await QueuedTask.Run(() =>
                MapFactory.Instance.CreateMap(name, mapType, viewingMode, basemap)).ConfigureAwait(false);

            if (openPane)
            {
                await FrameworkApplication.Panes.CreateMapPaneAsync(map).ConfigureAwait(false);
            }

            return JsonResult(new
            {
                name = map.Name,
                viewType,
                is3D = map.IsScene,
                basemap = basemap.ToString(),
                openedPane = openPane
            });
        }

        private static async Task<JsonObject> ActivateViewAsync(JsonObject args)
        {
            var name = RequireString(args, "name");
            var targetType = (GetString(args, "target_type") ?? "auto").ToLowerInvariant();

            // Check already open panes first
            foreach (var pane in FrameworkApplication.Panes)
            {
                if ((targetType == "auto" || targetType == "map") &&
                    pane is IMapPane mp &&
                    string.Equals(mp.MapView?.Map?.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    (pane as Pane)?.Activate();
                    return JsonResult(new { activated = name, type = "map", openedNewPane = false });
                }

                if ((targetType == "auto" || targetType == "layout") &&
                    pane is ILayoutPane lp &&
                    string.Equals(lp.LayoutView?.Layout?.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    (pane as Pane)?.Activate();
                    return JsonResult(new { activated = name, type = "layout", openedNewPane = false });
                }
            }

            // Otherwise resolve from project items and create pane
            if (targetType == "auto" || targetType == "map")
            {
                var map = await QueuedTask.Run(() =>
                    Project.Current?.GetItems<MapProjectItem>()
                        .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))?.GetMap()).ConfigureAwait(false);

                if (map != null)
                {
                    await FrameworkApplication.Panes.CreateMapPaneAsync(map).ConfigureAwait(false);
                    return JsonResult(new { activated = map.Name, type = "map", openedNewPane = true });
                }
            }

            if (targetType == "auto" || targetType == "layout")
            {
                var layout = await QueuedTask.Run(() =>
                    Project.Current?.GetItems<LayoutProjectItem>()
                        .FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase))?.GetLayout()).ConfigureAwait(false);

                if (layout != null)
                {
                    await FrameworkApplication.Panes.CreateLayoutPaneAsync(layout).ConfigureAwait(false);
                    return JsonResult(new { activated = layout.Name, type = "layout", openedNewPane = true });
                }
            }

            throw new InvalidOperationException($"No Map, Scene, or Layout named '{name}' found in the active project.");
        }

        private static Task<JsonObject> CaptureScreenshotAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var target = (GetString(args, "target") ?? "active").ToLowerInvariant();
                var name = GetString(args, "name");
                var width = GetInt(args, "width") ?? 1440;
                var height = GetInt(args, "height") ?? 900;
                var dpi = GetInt(args, "resolution") ?? 150;
                var returnBase64 = GetBool(args, "return_base64", defaultValue: true);

                var outPath = GetString(args, "output_path");
                if (string.IsNullOrWhiteSpace(outPath))
                {
                    var dir = Path.Combine(Path.GetTempPath(), "ArcGISProMcpScreenshots");
                    Directory.CreateDirectory(dir);
                    outPath = Path.Combine(dir, $"capture_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                }
                else
                {
                    var parent = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                }

                string capturedTarget;
                if (target == "layout" || (target == "active" && LayoutView.Active != null && MapView.Active == null))
                {
                    var layout = ResolveLayout(name);
                    var png = new PNGFormat { OutputFileName = outPath, Resolution = dpi };
                    layout.Export(png);
                    capturedTarget = $"Layout '{layout.Name}'";
                }
                else
                {
                    var mv = MapView.Active ?? throw new InvalidOperationException("No active MapView to capture.");
                    var png = new PNGFormat
                    {
                        OutputFileName = outPath,
                        Width = width,
                        Height = height,
                        Resolution = dpi
                    };
                    mv.Export(png);
                    capturedTarget = $"Map/Scene '{mv.Map.Name}'";
                }

                if (!File.Exists(outPath))
                    throw new IOException($"Screenshot export did not produce file '{outPath}'.");

                var summary = $"Captured {capturedTarget} to '{outPath}' ({dpi} DPI).";
                if (!returnBase64)
                    return JsonResult(new { target = capturedTarget, outputPath = outPath, resolution = dpi });

                var base64 = Convert.ToBase64String(File.ReadAllBytes(outPath));
                return ImageAndTextResult(summary, base64, "image/png");
            });
        }
    }
}
