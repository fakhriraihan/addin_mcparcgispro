using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGIS.Core.CIM;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class NavigationAnd3DModule : IToolModule
    {
        public string Category => "2D Navigation, Bookmarks & 3D Scene";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_get_map_extent", "2D Navigation, Bookmarks & 3D Scene",
                "Get the current active map view extent (xmin, ymin, xmax, ymax), scale, rotation, and spatial reference WKID.",
                new Dictionary<string, object>(), Array.Empty<string>()),

            new("arcgis_zoom_to_extent", "2D Navigation, Bookmarks & 3D Scene",
                "Zoom the active Map or 3D Scene to a layer, selected features, full map extent, or explicit bounding box coordinates.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Optional layer name to zoom to."),
                    ["selected_only"] = Prop("boolean", "If true, zoom only to selected features (default false)."),
                    ["full_extent"] = Prop("boolean", "If true, zoom to combined extent of all visible layers."),
                    ["xmin"] = Prop("number", "Minimum X coordinate."),
                    ["ymin"] = Prop("number", "Minimum Y coordinate."),
                    ["xmax"] = Prop("number", "Maximum X coordinate."),
                    ["ymax"] = Prop("number", "Maximum Y coordinate."),
                    ["wkid"] = Prop("integer", "Optional WKID of bounding box coordinates (e.g. 4326 for WGS84 lon/lat).")
                }, Array.Empty<string>()),

            new("arcgis_get_camera", "2D Navigation, Bookmarks & 3D Scene",
                "Get the active 2D/3D MapView Camera properties: X, Y, Z (elevation/altitude), Scale, Heading, Pitch, Roll, and WKID.",
                new Dictionary<string, object>(), Array.Empty<string>()),

            new("arcgis_set_camera", "2D Navigation, Bookmarks & 3D Scene",
                "Position and tilt the active 2D Map or 3D Scene Camera (X, Y, Z altitude, Scale, Heading, Pitch, Roll) with smooth animation.",
                new Dictionary<string, object>
                {
                    ["x"] = Prop("number", "Camera X / Longitude."),
                    ["y"] = Prop("number", "Camera Y / Latitude."),
                    ["z"] = Prop("number", "Camera Z / Altitude in map units or meters (3D Scene)."),
                    ["scale"] = Prop("number", "Map scale denominator (2D) or distance."),
                    ["heading"] = Prop("number", "Compass heading in degrees (0 = North, -90/270 = East/West depending onPro camera convention)."),
                    ["pitch"] = Prop("number", "3D camera tilt pitch in degrees (-90 = straight down, 0 = horizon)."),
                    ["roll"] = Prop("number", "Camera roll in degrees."),
                    ["wkid"] = Prop("integer", "Optional spatial reference WKID for X/Y coordinates."),
                    ["duration_ms"] = Prop("integer", "Animation duration in milliseconds (default 500).")
                }, Array.Empty<string>()),

            new("arcgis_manage_bookmarks", "2D Navigation, Bookmarks & 3D Scene",
                "List, create, zoom to, or delete spatial bookmarks in a Map or 3D Scene.",
                new Dictionary<string, object>
                {
                    ["action"] = EnumProp("Bookmark operation.", "list", "create", "zoom", "delete"),
                    ["bookmark_name"] = Prop("string", "Bookmark name (required for create, zoom, delete)."),
                    ["map_name"] = Prop("string", "Optional target map name (default: active map).")
                }, new[] { "action" }),

            new("arcgis_configure_3d_layer", "2D Navigation, Bookmarks & 3D Scene",
                "Configure 3D extrusion (e.g. extruding building footprints by height/floors attribute) and 3D elevation mode on a FeatureLayer.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Target FeatureLayer name."),
                    ["extrusion_type"] = EnumProp("3D extrusion mode.", "None", "BaseHeight", "MinHeight", "MaxHeight", "Absolute"),
                    ["extrusion_expression"] = Prop("string", "Height SQL/VB/Arcade expression or constant, e.g. '[HEIGHT]' or '[FLOORS] * 3.5' or '50'."),
                    ["elevation_mode"] = EnumProp("Surface elevation mode.", "OnGround", "RelativeToGround", "AbsoluteHeight"),
                    ["vertical_offset"] = Prop("number", "Optional vertical Z offset in meters/map units."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name (default: active scene).")
                }, new[] { "layer_name" })
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_get_map_extent" => GetMapExtentAsync(),
                "arcgis_zoom_to_extent" => ZoomToExtentAsync(args),
                "arcgis_get_camera" => GetCameraAsync(),
                "arcgis_set_camera" => SetCameraAsync(args),
                "arcgis_manage_bookmarks" => ManageBookmarksAsync(args),
                "arcgis_configure_3d_layer" => Configure3DLayerAsync(args),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static Task<JsonObject> GetMapExtentAsync()
        {
            return QueuedTask.Run(() =>
            {
                var mv = MapView.Active ?? throw new InvalidOperationException("No active map view.");
                var ext = mv.Extent;
                var cam = mv.Camera;
                return JsonResult(new
                {
                    mapName = mv.Map.Name,
                    is3D = mv.Map.IsScene,
                    xmin = ext.XMin,
                    ymin = ext.YMin,
                    xmax = ext.XMax,
                    ymax = ext.YMax,
                    width = ext.Width,
                    height = ext.Height,
                    scale = cam?.Scale,
                    heading = cam?.Heading,
                    wkid = ext.SpatialReference?.Wkid,
                    crsName = ext.SpatialReference?.Name
                });
            });
        }

        private static Task<JsonObject> ZoomToExtentAsync(JsonObject args)
        {
            return QueuedTask.Run(async () =>
            {
                var mv = MapView.Active ?? throw new InvalidOperationException("No active map view.");
                var layerName = GetString(args, "layer_name");
                var selectedOnly = GetBool(args, "selected_only", false);
                var fullExtent = GetBool(args, "full_extent", false);

                if (!string.IsNullOrWhiteSpace(layerName))
                {
                    var layer = FindLayer(mv.Map, layerName!);
                    await mv.ZoomToAsync(layer, selectedOnly, TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
                    return JsonResult(new { zoomedTo = layer.Name, selectedOnly });
                }

                if (selectedOnly)
                {
                    await mv.ZoomToSelectedAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
                    return JsonResult(new { zoomedTo = "selected_features" });
                }

                if (fullExtent)
                {
                    var visibleLayers = mv.Map.GetLayersAsFlattenedList().Where(l => l.IsVisible).ToList();
                    await mv.ZoomToAsync(visibleLayers, false, TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
                    return JsonResult(new { zoomedTo = "full_visible_extent", layerCount = visibleLayers.Count });
                }

                var xmin = GetDouble(args, "xmin");
                var ymin = GetDouble(args, "ymin");
                var xmax = GetDouble(args, "xmax");
                var ymax = GetDouble(args, "ymax");

                if (xmin.HasValue && ymin.HasValue && xmax.HasValue && ymax.HasValue)
                {
                    var wkid = GetInt(args, "wkid");
                    var sr = wkid.HasValue
                        ? SpatialReferenceBuilder.CreateSpatialReference(wkid.Value)
                        : mv.Map.SpatialReference;
                    var env = EnvelopeBuilderEx.CreateEnvelope(xmin.Value, ymin.Value, xmax.Value, ymax.Value, sr);
                    await mv.ZoomToAsync(env, TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
                    return JsonResult(new { zoomedTo = "bounding_box", xmin, ymin, xmax, ymax, wkid = sr?.Wkid });
                }

                throw new ArgumentException("Specify 'layer_name', 'selected_only: true', 'full_extent: true', or 'xmin/ymin/xmax/ymax'.");
            });
        }

        private static Task<JsonObject> GetCameraAsync()
        {
            return QueuedTask.Run(() =>
            {
                var mv = MapView.Active ?? throw new InvalidOperationException("No active map view.");
                var cam = mv.Camera ?? throw new InvalidOperationException("Active MapView has no Camera.");
                return JsonResult(new
                {
                    mapName = mv.Map.Name,
                    is3D = mv.Map.IsScene,
                    viewingMode = mv.ViewingMode.ToString(),
                    x = cam.X,
                    y = cam.Y,
                    z = cam.Z,
                    scale = cam.Scale,
                    heading = cam.Heading,
                    pitch = cam.Pitch,
                    roll = cam.Roll,
                    viewpoint = cam.Viewpoint.ToString(),
                    wkid = cam.SpatialReference?.Wkid
                });
            });
        }

        private static Task<JsonObject> SetCameraAsync(JsonObject args)
        {
            return QueuedTask.Run(async () =>
            {
                var mv = MapView.Active ?? throw new InvalidOperationException("No active map view.");
                var cam = mv.Camera ?? throw new InvalidOperationException("Active MapView has no Camera.");

                var wkid = GetInt(args, "wkid");
                if (wkid.HasValue)
                    cam.SpatialReference = SpatialReferenceBuilder.CreateSpatialReference(wkid.Value);

                if (GetDouble(args, "x") is double x) cam.X = x;
                if (GetDouble(args, "y") is double y) cam.Y = y;
                if (GetDouble(args, "z") is double z) cam.Z = z;
                if (GetDouble(args, "scale") is double scale) cam.Scale = scale;
                if (GetDouble(args, "heading") is double heading) cam.Heading = heading;
                if (GetDouble(args, "pitch") is double pitch) cam.Pitch = pitch;
                if (GetDouble(args, "roll") is double roll) cam.Roll = roll;

                var durationMs = GetInt(args, "duration_ms") ?? 500;
                await mv.ZoomToAsync(cam, TimeSpan.FromMilliseconds(durationMs)).ConfigureAwait(false);

                return JsonResult(new
                {
                    mapName = mv.Map.Name,
                    x = cam.X,
                    y = cam.Y,
                    z = cam.Z,
                    scale = cam.Scale,
                    heading = cam.Heading,
                    pitch = cam.Pitch,
                    roll = cam.Roll
                });
            });
        }

        private static Task<JsonObject> ManageBookmarksAsync(JsonObject args)
        {
            return QueuedTask.Run(async () =>
            {
                var action = RequireString(args, "action").ToLowerInvariant();
                var map = ResolveMap(GetString(args, "map_name"));

                switch (action)
                {
                    case "list":
                    {
                        var bms = map.GetBookmarks().Select(b => new { name = b.Name, mapURI = b.MapURI }).ToList();
                        return JsonResult(new { mapName = map.Name, count = bms.Count, bookmarks = bms });
                    }
                    case "create":
                    {
                        var mv = MapView.Active ?? throw new InvalidOperationException("An active MapView is required to create a bookmark.");
                        var bmName = RequireString(args, "bookmark_name");
                        var bm = mv.Map.AddBookmark(mv, bmName);
                        return JsonResult(new { action = "create", bookmark = bm.Name, mapName = mv.Map.Name });
                    }
                    case "zoom":
                    {
                        var mv = MapView.Active ?? throw new InvalidOperationException("An active MapView is required to zoom to a bookmark.");
                        var bmName = RequireString(args, "bookmark_name");
                        var bm = mv.Map.GetBookmarks().FirstOrDefault(b => string.Equals(b.Name, bmName, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new InvalidOperationException($"Bookmark '{bmName}' not found.");
                        await mv.ZoomToAsync(bm, TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                        return JsonResult(new { action = "zoom", bookmark = bm.Name });
                    }
                    case "delete":
                    {
                        var bmName = RequireString(args, "bookmark_name");
                        var bm = map.GetBookmarks().FirstOrDefault(b => string.Equals(b.Name, bmName, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new InvalidOperationException($"Bookmark '{bmName}' not found.");
                        map.RemoveBookmark(bm);
                        return JsonResult(new { action = "delete", deleted = bmName });
                    }
                    default:
                        throw new ArgumentException($"Unsupported bookmark action '{action}'.");
                }
            });
        }

        private static Task<JsonObject> Configure3DLayerAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var fl = FindFeatureLayer(map, RequireString(args, "layer_name"));

                var cimDef = fl.GetDefinition()
                             ?? throw new InvalidOperationException($"Could not read CIM definition for layer '{fl.Name}'.");

                var cimNode = JsonNode.Parse(cimDef.ToJson())?.AsObject()
                              ?? throw new InvalidOperationException("Failed to parse layer CIM JSON.");

                var extTypeStr = GetString(args, "extrusion_type");
                if (!string.IsNullOrWhiteSpace(extTypeStr))
                {
                    var cimExtType = extTypeStr!.ToLowerInvariant() switch
                    {
                        "baseheight" or "base" => "Base",
                        "minheight" or "minz" => "MinZ",
                        "maxheight" or "maxz" => "MaxZ",
                        "absolute" => "Absolute",
                        _ => "None"
                    };

                    if (cimExtType == "None")
                    {
                        cimNode.Remove("extrusion");
                    }
                    else
                    {
                        cimNode["extrusion"] = new JsonObject
                        {
                            ["type"] = "CIMFeatureExtrusion",
                            ["extrusionType"] = cimExtType,
                            ["extrusionExpression"] = GetString(args, "extrusion_expression") ?? "10"
                        };
                    }
                }

                var elevMode = GetString(args, "elevation_mode");
                if (!string.IsNullOrWhiteSpace(elevMode))
                {
                    var mode = elevMode!.ToLowerInvariant();
                    if (mode == "absoluteheight" || mode == "absolute")
                    {
                        cimNode.Remove("layerElevation");
                    }
                    else
                    {
                        var elevSurface = map.GetElevationSurfaceLayers().FirstOrDefault();
                        if (elevSurface != null)
                        {
                            cimNode["layerElevation"] = new JsonObject
                            {
                                ["type"] = "CIMLayerElevationSurface",
                                ["elevationSurfaceLayerURI"] = elevSurface.URI
                            };
                        }
                    }
                }

                if (GetDouble(args, "vertical_offset") is double zOffset)
                {
                    var props3d = cimNode["layer3DProperties"] as JsonObject ?? new JsonObject { ["type"] = "CIM3DLayerProperties" };
                    props3d["verticalExaggeration"] = 1.0;
                    cimNode["layer3DProperties"] = props3d;
                    if (cimNode["layerElevation"] is JsonObject le)
                        le["verticalOffset"] = zOffset;
                }

                var updatedCim = (CIMBaseLayer)CIMObject.FromJson(cimNode.ToJsonString());
                fl.SetDefinition(updatedCim);

                return JsonResult(new
                {
                    layer = fl.Name,
                    map = map.Name,
                    extrusion = cimNode["extrusion"],
                    layerElevation = cimNode["layerElevation"]
                });
            });
        }
    }
}
