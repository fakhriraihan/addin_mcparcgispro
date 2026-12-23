using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGIS.Core.CIM;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Layouts;
using ArcGIS.Desktop.Mapping;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class LayoutAndCartographyModule : IToolModule
    {
        public string Category => "Cartography, Layouts & Publication Export";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_create_layout", "Cartography, Layouts & Publication Export",
                "Create a new ArcGIS Pro page Layout (ISO A4/A3/A2/A1/A0, Letter/Legal/Tabloid, or custom millimeter dimensions) in Portrait or Landscape and open its Layout pane.",
                new Dictionary<string, object>
                {
                    ["name"] = Prop("string", "Name of the new layout."),
                    ["paper_size"] = EnumProp("Preset paper size (default A4).", "A4", "A3", "A2", "A1", "A0", "LETTER", "LEGAL", "TABLOID", "CUSTOM"),
                    ["orientation"] = EnumProp("Page orientation (default LANDSCAPE).", "LANDSCAPE", "PORTRAIT"),
                    ["width_mm"] = Prop("number", "Custom page width in millimeters (overrides paper_size)."),
                    ["height_mm"] = Prop("number", "Custom page height in millimeters (overrides paper_size)."),
                    ["open_pane"] = Prop("boolean", "Open and focus the layout pane after creation (default true).")
                }, new[] { "name" }),

            new("arcgis_list_layout_elements", "Cartography, Layouts & Publication Export",
                "List all elements on a Layout with their names, types, visibility, millimeter bounding boxes, text strings, and MapFrame scale/camera info.",
                new Dictionary<string, object>
                {
                    ["layout_name"] = Prop("string", "Target layout name (default: active layout).")
                }, Array.Empty<string>()),

            new("arcgis_add_layout_element", "Cartography, Layouts & Publication Export",
                "Add cartographic elements to a Layout using page coordinates (origin = bottom-left): map_frame, text, paragraph_text, rectangle (neatline / sidebar / title block), line, picture (logo/image), north_arrow, scale_bar, or legend.",
                new Dictionary<string, object>
                {
                    ["layout_name"] = Prop("string", "Target layout name (default: active layout)."),
                    ["element_type"] = EnumProp("Type of cartographic element to add.", "map_frame", "text", "paragraph_text", "rectangle", "line", "picture", "north_arrow", "scale_bar", "legend"),
                    ["element_name"] = Prop("string", "Optional element name in the Layout Contents tree."),
                    ["xmin_mm"] = Prop("number", "Left X coordinate in page units (mm for layouts created with arcgis_create_layout)."),
                    ["ymin_mm"] = Prop("number", "Bottom Y coordinate in page units."),
                    ["xmax_mm"] = Prop("number", "Right X coordinate (required for frames, rectangles, lines, pictures, surrounds)."),
                    ["ymax_mm"] = Prop("number", "Top Y coordinate (required for frames, rectangles, lines, pictures, surrounds)."),
                    ["text"] = Prop("string", "Text content for 'text' or 'paragraph_text'."),
                    ["font_family"] = Prop("string", "Font family (default 'Segoe UI')."),
                    ["font_size"] = Prop("number", "Font size in points (default 16 for text, 10 for paragraph_text)."),
                    ["font_style"] = EnumProp("Font style (default Regular).", "Regular", "Bold", "Italic"),
                    ["color"] = Prop("string", "Text color or line/stroke color in '#RRGGBB' (default '#111111')."),
                    ["fill_color"] = Prop("string", "Fill color for 'rectangle' in '#RRGGBB' or 'transparent' (default 'transparent' for neatlines)."),
                    ["stroke_width"] = Prop("number", "Border/line stroke width in points (default 1.2)."),
                    ["image_path"] = Prop("string", "Local image file path (.png/.jpg) when element_type='picture'."),
                    ["map_name"] = Prop("string", "Target Map/Scene name when element_type='map_frame' (default: active map)."),
                    ["zoom_layer"] = Prop("string", "Optional layer name to zoom the new map_frame to."),
                    ["map_scale"] = Prop("number", "Optional explicit scale denominator (e.g. 25000 for 1:25,000) for map_frame."),
                    ["map_frame_name"] = Prop("string", "Target MapFrame name for north_arrow, scale_bar, or legend (default: first MapFrame on layout)."),
                    ["style_query"] = Prop("string", "Optional style search keyword for north_arrow, scale_bar, or legend.")
                }, new[] { "element_type", "xmin_mm", "ymin_mm" }),

            new("arcgis_modify_layout_element", "Cartography, Layouts & Publication Export",
                "Move, resize, rename, hide/show, update text, adjust MapFrame camera/scale/layer extent, or delete an existing element on a Layout.",
                new Dictionary<string, object>
                {
                    ["layout_name"] = Prop("string", "Target layout name (default: active layout)."),
                    ["element_name"] = Prop("string", "Existing element name on the layout."),
                    ["action"] = EnumProp("Modification action (default update).", "update", "delete"),
                    ["new_name"] = Prop("string", "Optional new element name."),
                    ["visible"] = Prop("boolean", "Optional visibility toggle."),
                    ["xmin_mm"] = Prop("number", "Optional new left X position."),
                    ["ymin_mm"] = Prop("number", "Optional new bottom Y position."),
                    ["width_mm"] = Prop("number", "Optional new width."),
                    ["height_mm"] = Prop("number", "Optional new height."),
                    ["text"] = Prop("string", "Optional updated text string for text elements."),
                    ["map_scale"] = Prop("number", "Optional new scale denominator if the element is a MapFrame."),
                    ["zoom_layer"] = Prop("string", "Optional layer name inside the MapFrame's map to zoom the MapFrame camera to.")
                }, new[] { "element_name" }),

            new("arcgis_export_map", "Cartography, Layouts & Publication Export",
                "Export the active 2D Map or 3D Scene view to PNG, JPEG, PDF, SVG, or TIFF.",
                new Dictionary<string, object>
                {
                    ["output_path"] = Prop("string", "Output file path (.png, .jpg, .pdf, .svg, .tif)."),
                    ["width"] = Prop("integer", "Output width in pixels (default 1920)."),
                    ["height"] = Prop("integer", "Output height in pixels (default 1080)."),
                    ["resolution"] = Prop("integer", "DPI resolution (default 200).")
                }, new[] { "output_path" }),

            new("arcgis_export_layout", "Cartography, Layouts & Publication Export",
                "Export a Layout to publication-quality PDF (with embedded fonts & vector layers), PNG, JPEG, SVG, or TIFF.",
                new Dictionary<string, object>
                {
                    ["layout_name"] = Prop("string", "Layout name (default: active layout)."),
                    ["output_path"] = Prop("string", "Output file path (.pdf, .png, .jpg, .svg, .tif)."),
                    ["resolution"] = Prop("integer", "DPI resolution (default 300)."),
                    ["embed_fonts"] = Prop("boolean", "Embed fonts in PDF export (default true).")
                }, new[] { "output_path" })
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_create_layout" => CreateLayoutAsync(args),
                "arcgis_list_layout_elements" => ListLayoutElementsAsync(args),
                "arcgis_add_layout_element" => AddLayoutElementAsync(args),
                "arcgis_modify_layout_element" => ModifyLayoutElementAsync(args),
                "arcgis_export_map" => ExportMapAsync(args),
                "arcgis_export_layout" => ExportLayoutAsync(args),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static async Task<JsonObject> CreateLayoutAsync(JsonObject args)
        {
            var name = RequireString(args, "name");
            var paper = (GetString(args, "paper_size") ?? "A4").ToUpperInvariant();
            var orientation = (GetString(args, "orientation") ?? "LANDSCAPE").ToUpperInvariant();
            var openPane = GetBool(args, "open_pane", defaultValue: true);

            var (presetW, presetH) = paper switch
            {
                "A3" => (297.0, 420.0),
                "A2" => (420.0, 594.0),
                "A1" => (594.0, 841.0),
                "A0" => (841.0, 1189.0),
                "LETTER" => (215.9, 279.4),
                "LEGAL" => (215.9, 355.6),
                "TABLOID" => (279.4, 431.8),
                _ => (210.0, 297.0) // A4
            };

            double wMm = GetDouble(args, "width_mm") ?? presetW;
            double hMm = GetDouble(args, "height_mm") ?? presetH;

            if (args["width_mm"] == null && args["height_mm"] == null)
            {
                if (orientation == "LANDSCAPE" && wMm < hMm) (wMm, hMm) = (hMm, wMm);
                else if (orientation == "PORTRAIT" && wMm > hMm) (wMm, hMm) = (hMm, wMm);
            }

            var layout = await QueuedTask.Run(() =>
            {
                var lyt = LayoutFactory.Instance.CreateLayout(wMm, hMm, LinearUnit.Millimeters);
                lyt.SetName(name);
                return lyt;
            }).ConfigureAwait(false);

            if (openPane)
            {
                await FrameworkApplication.Panes.CreateLayoutPaneAsync(layout).ConfigureAwait(false);
            }

            return JsonResult(new
            {
                name = layout.Name,
                paperSize = paper,
                orientation,
                widthMm = wMm,
                heightMm = hMm,
                units = "Millimeters",
                origin = "Bottom-Left (0, 0)"
            });
        }

        private static Task<JsonObject> ListLayoutElementsAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var layout = ResolveLayout(GetString(args, "layout_name"));
                var page = layout.GetPage();

                var elements = layout.GetElementsAsFlattenedList().Select(e =>
                {
                    var b = e.GetBounds();
                    string? textVal = null;
                    double? mapScale = null;
                    string? linkedMap = null;

                    if (e is GraphicElement ge && ge.GetGraphic() is CIMTextGraphic tg)
                        textVal = tg.Text;

                    if (e is MapFrame mf)
                    {
                        linkedMap = mf.Map?.Name;
                        mapScale = mf.Camera?.Scale;
                    }

                    return new
                    {
                        name = e.Name,
                        type = e.GetType().Name,
                        isVisible = e.IsVisible,
                        xmin = Math.Round(b.XMin, 2),
                        ymin = Math.Round(b.YMin, 2),
                        xmax = Math.Round(b.XMax, 2),
                        ymax = Math.Round(b.YMax, 2),
                        width = Math.Round(e.GetWidth(), 2),
                        height = Math.Round(e.GetHeight(), 2),
                        text = textVal,
                        linkedMap,
                        mapScale
                    };
                }).ToList();

                return JsonResult(new
                {
                    layoutName = layout.Name,
                    pageWidth = page.Width,
                    pageHeight = page.Height,
                    pageUnits = page.Units.Name,
                    elementCount = elements.Count,
                    elements
                });
            });
        }

        private static Task<JsonObject> AddLayoutElementAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var layout = ResolveLayout(GetString(args, "layout_name"));
                var elemType = RequireString(args, "element_type").ToLowerInvariant();
                var customName = GetString(args, "element_name");

                var xmin = GetDouble(args, "xmin_mm") ?? throw new ArgumentException("Missing 'xmin_mm'.");
                var ymin = GetDouble(args, "ymin_mm") ?? throw new ArgumentException("Missing 'ymin_mm'.");
                var xmax = GetDouble(args, "xmax_mm") ?? (xmin + 50.0);
                var ymax = GetDouble(args, "ymax_mm") ?? (ymin + 30.0);

                var env = EnvelopeBuilderEx.CreateEnvelope(
                    new Coordinate2D(Math.Min(xmin, xmax), Math.Min(ymin, ymax)),
                    new Coordinate2D(Math.Max(xmin, xmax), Math.Max(ymin, ymax)));

                Element created;

                switch (elemType)
                {
                    case "map_frame":
                    {
                        var map = ResolveMap(GetString(args, "map_name"));
                        var mf = ElementFactory.Instance.CreateMapFrameElement(layout, env, map, customName);

                        var zoomLayerName = GetString(args, "zoom_layer");
                        if (!string.IsNullOrWhiteSpace(zoomLayerName))
                        {
                            var lyr = FindLayer(map, zoomLayerName!);
                            mf.SetCamera(lyr);
                        }

                        if (GetDouble(args, "map_scale") is double scale && scale > 0 && mf.Camera != null)
                        {
                            var cam = mf.Camera;
                            cam.Scale = scale;
                            mf.SetCamera(cam);
                        }

                        created = mf;
                        break;
                    }

                    case "text":
                    {
                        var text = GetString(args, "text") ?? "MAP TITLE";
                        var fontFamily = GetString(args, "font_family") ?? "Segoe UI";
                        var fontSize = GetDouble(args, "font_size") ?? 16.0;
                        var fontStyle = GetString(args, "font_style") ?? "Bold";
                        var color = ParseColor(GetString(args, "color") ?? "#111111");

                        var pt = MapPointBuilderEx.CreateMapPoint(xmin, ymin);
                        var sym = SymbolFactory.Instance.ConstructTextSymbol(color, fontSize, fontFamily, fontStyle);
                        created = ElementFactory.Instance.CreateTextGraphicElement(
                            layout, TextType.PointText, pt, sym, text, customName);
                        break;
                    }

                    case "paragraph_text":
                    {
                        var text = GetString(args, "text") ?? "";
                        var fontFamily = GetString(args, "font_family") ?? "Segoe UI";
                        var fontSize = GetDouble(args, "font_size") ?? 10.0;
                        var fontStyle = GetString(args, "font_style") ?? "Regular";
                        var color = ParseColor(GetString(args, "color") ?? "#222222");

                        var sym = SymbolFactory.Instance.ConstructTextSymbol(color, fontSize, fontFamily, fontStyle);
                        created = ElementFactory.Instance.CreateTextGraphicElement(
                            layout, TextType.RectangleParagraph, env, sym, text, customName);
                        break;
                    }

                    case "rectangle":
                    {
                        var fillSpec = GetString(args, "fill_color") ?? "transparent";
                        var strokeColor = ParseColor(GetString(args, "color") ?? "#222222");
                        var strokeWidth = GetDouble(args, "stroke_width") ?? 1.2;

                        var stroke = SymbolFactory.Instance.ConstructStroke(strokeColor, strokeWidth, SimpleLineStyle.Solid);
                        var fillStyle = string.Equals(fillSpec, "transparent", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(fillSpec, "none", StringComparison.OrdinalIgnoreCase)
                            ? SimpleFillStyle.Null
                            : SimpleFillStyle.Solid;
                        var fillColor = ParseColor(fillSpec);

                        var polySym = SymbolFactory.Instance.ConstructPolygonSymbol(fillColor, fillStyle, stroke);
                        created = ElementFactory.Instance.CreateGraphicElement(layout, env, polySym, customName);
                        break;
                    }

                    case "line":
                    {
                        var strokeColor = ParseColor(GetString(args, "color") ?? "#222222");
                        var strokeWidth = GetDouble(args, "stroke_width") ?? 1.0;
                        var lineSym = SymbolFactory.Instance.ConstructLineSymbol(strokeColor, strokeWidth, SimpleLineStyle.Solid);
                        var lineGeom = PolylineBuilderEx.CreatePolyline(new[]
                        {
                            new Coordinate2D(xmin, ymin),
                            new Coordinate2D(xmax, ymax)
                        });
                        created = ElementFactory.Instance.CreateGraphicElement(layout, lineGeom, lineSym, customName);
                        break;
                    }

                    case "picture":
                    {
                        var imgPath = RequireString(args, "image_path");
                        if (!File.Exists(imgPath))
                            throw new FileNotFoundException($"Image file not found at '{imgPath}'.");
                        created = ElementFactory.Instance.CreatePictureGraphicElement(layout, env, imgPath, customName);
                        break;
                    }

                    case "north_arrow":
                    case "scale_bar":
                    case "legend":
                    {
                        var mfName = GetString(args, "map_frame_name");
                        var mf = (string.IsNullOrWhiteSpace(mfName)
                            ? layout.GetElementsAsFlattenedList().OfType<MapFrame>().FirstOrDefault()
                            : layout.FindElement(mfName!) as MapFrame)
                            ?? throw new InvalidOperationException("No MapFrame found on layout. Add a 'map_frame' element first.");

                        var styleQuery = GetString(args, "style_query") ?? "";
                        var style = Project.Current?.GetItems<StyleProjectItem>()
                            .FirstOrDefault(s => s.Name == "ArcGIS 2D")
                            ?? Project.Current?.GetItems<StyleProjectItem>().FirstOrDefault();

                        MapSurroundInfo surroundInfo = elemType switch
                        {
                            "north_arrow" => new NorthArrowInfo
                            {
                                MapFrameName = mf.Name,
                                NorthArrowStyleItem = style?.SearchNorthArrows(styleQuery).FirstOrDefault()
                                    ?? style?.SearchNorthArrows("").FirstOrDefault()
                            },
                            "scale_bar" => new ScaleBarInfo
                            {
                                MapFrameName = mf.Name,
                                ScaleBarStyleItem = style?.SearchScaleBars(styleQuery).FirstOrDefault()
                                    ?? style?.SearchScaleBars("").FirstOrDefault()
                            },
                            _ => new LegendInfo
                            {
                                MapFrameName = mf.Name,
                                LegendStyleItem = style?.SearchLegends(styleQuery).FirstOrDefault()
                                    ?? style?.SearchLegends("").FirstOrDefault()
                            }
                        };

                        created = ElementFactory.Instance.CreateMapSurroundElement(
                            layout, env, surroundInfo, customName);
                        break;
                    }

                    default:
                        throw new ArgumentException($"Unsupported element_type '{elemType}'.");
                }

                var b = created.GetBounds();
                return JsonResult(new
                {
                    layout = layout.Name,
                    elementName = created.Name,
                    elementType = created.GetType().Name,
                    xmin = Math.Round(b.XMin, 2),
                    ymin = Math.Round(b.YMin, 2),
                    xmax = Math.Round(b.XMax, 2),
                    ymax = Math.Round(b.YMax, 2)
                });
            });
        }

        private static Task<JsonObject> ModifyLayoutElementAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var layout = ResolveLayout(GetString(args, "layout_name"));
                var elemName = RequireString(args, "element_name");
                var action = (GetString(args, "action") ?? "update").ToLowerInvariant();

                var elem = layout.FindElement(elemName)
                           ?? layout.GetElementsAsFlattenedList()
                               .FirstOrDefault(e => string.Equals(e.Name, elemName, StringComparison.OrdinalIgnoreCase))
                           ?? throw new InvalidOperationException($"Element '{elemName}' not found on layout '{layout.Name}'.");

                if (action == "delete")
                {
                    layout.DeleteElement(elem);
                    return JsonResult(new { layout = layout.Name, deleted = elemName });
                }

                if (GetDouble(args, "xmin_mm") is double x) elem.SetX(x);
                if (GetDouble(args, "ymin_mm") is double y) elem.SetY(y);
                if (GetDouble(args, "width_mm") is double w && w > 0) elem.SetWidth(w);
                if (GetDouble(args, "height_mm") is double h && h > 0) elem.SetHeight(h);
                if (args["visible"] != null) elem.SetVisible(GetBool(args, "visible", true));

                if (GetString(args, "text") is string newText && elem is GraphicElement ge)
                {
                    var g = ge.GetGraphic();
                    if (g is CIMTextGraphic tg)
                    {
                        tg.Text = newText;
                        ge.SetGraphic(tg);
                    }
                }

                if (elem is MapFrame mf)
                {
                    var zoomLayer = GetString(args, "zoom_layer");
                    if (!string.IsNullOrWhiteSpace(zoomLayer) && mf.Map != null)
                    {
                        var lyr = FindLayer(mf.Map, zoomLayer!);
                        mf.SetCamera(lyr);
                    }

                    if (GetDouble(args, "map_scale") is double scale && scale > 0 && mf.Camera != null)
                    {
                        var cam = mf.Camera;
                        cam.Scale = scale;
                        mf.SetCamera(cam);
                    }
                }

                var newName = GetString(args, "new_name");
                if (!string.IsNullOrWhiteSpace(newName))
                    elem.SetName(newName!);

                var b = elem.GetBounds();
                return JsonResult(new
                {
                    layout = layout.Name,
                    elementName = elem.Name,
                    isVisible = elem.IsVisible,
                    xmin = Math.Round(b.XMin, 2),
                    ymin = Math.Round(b.YMin, 2),
                    xmax = Math.Round(b.XMax, 2),
                    ymax = Math.Round(b.YMax, 2)
                });
            });
        }

        private static Task<JsonObject> ExportMapAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var mv = MapView.Active ?? throw new InvalidOperationException("No active MapView.");
                var outputPath = RequireString(args, "output_path");
                var width = GetInt(args, "width") ?? 1920;
                var height = GetInt(args, "height") ?? 1080;
                var resolution = GetInt(args, "resolution") ?? 200;

                EnsureOutputDirectory(outputPath);
                var format = BuildExportFormat(outputPath, resolution, width, height, embedFonts: true);
                mv.Export(format);

                return JsonResult(new
                {
                    exported = mv.Map.Name,
                    outputPath,
                    width,
                    height,
                    resolution
                });
            });
        }

        private static Task<JsonObject> ExportLayoutAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var layout = ResolveLayout(GetString(args, "layout_name"));
                var outputPath = RequireString(args, "output_path");
                var resolution = GetInt(args, "resolution") ?? 300;
                var embedFonts = GetBool(args, "embed_fonts", defaultValue: true);

                EnsureOutputDirectory(outputPath);
                var format = BuildExportFormat(outputPath, resolution, width: null, height: null, embedFonts);
                layout.Export(format);

                return JsonResult(new
                {
                    exported = layout.Name,
                    outputPath,
                    resolution,
                    format = format.GetType().Name
                });
            });
        }

        private static void EnsureOutputDirectory(string filePath)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }

        private static ExportFormat BuildExportFormat(string outputPath, int resolution, int? width, int? height, bool embedFonts)
        {
            var ext = Path.GetExtension(outputPath).ToLowerInvariant();
            ExportFormat fmt = ext switch
            {
                ".jpg" or ".jpeg" => new JPEGFormat { OutputFileName = outputPath, Resolution = resolution },
                ".pdf" => new PDFFormat { OutputFileName = outputPath, Resolution = resolution, DoEmbedFonts = embedFonts },
                ".svg" => new SVGFormat { OutputFileName = outputPath, Resolution = resolution, DoEmbedFonts = embedFonts },
                ".tif" or ".tiff" => new TIFFFormat { OutputFileName = outputPath, Resolution = resolution },
                _ => new PNGFormat { OutputFileName = outputPath, Resolution = resolution }
            };

            if (width.HasValue && height.HasValue)
            {
                fmt.Width = width.Value;
                fmt.Height = height.Value;
            }

            return fmt;
        }
    }
}
