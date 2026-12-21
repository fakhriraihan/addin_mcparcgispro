"""
Offline/fallback tool, resource, and prompt schemas for ArcGIS Pro MCP v2.0.
Mirrors the 38 tools, 5 resources, and 3 prompts exposed by ArcGISProMcpAddIn.
"""

from __future__ import annotations

from typing import Any, Dict, List


def _tool(
    name: str,
    category: str,
    description: str,
    properties: Dict[str, Any],
    required: List[str] | None = None,
) -> Dict[str, Any]:
    return {
        "name": name,
        "description": f"[{category}] {description}",
        "inputSchema": {
            "type": "object",
            "properties": properties,
            "required": required or [],
        },
    }


def _prop(ptype: str, desc: str) -> Dict[str, Any]:
    return {"type": ptype, "description": desc}


def _enum(desc: str, values: List[str]) -> Dict[str, Any]:
    return {"type": "string", "description": desc, "enum": values}


def _arr(desc: str, item_type: str = "string") -> Dict[str, Any]:
    return {"type": "array", "description": desc, "items": {"type": item_type}}


FALLBACK_TOOLS: List[Dict[str, Any]] = [
    # 1. Project & View Management
    _tool(
        "arcgis_get_project_info",
        "Project & View Management",
        "Get comprehensive metadata for the active ArcGIS Pro project: path, default GDB, maps, 3D scenes, layouts, styles, geodatabases, active view, and unsaved edit state.",
        {},
    ),
    _tool(
        "arcgis_manage_project",
        "Project & View Management",
        "Create, open, save, or save-as an ArcGIS Pro project (.aprx).",
        {
            "action": _enum("Project action to perform.", ["save", "save_as", "open", "create"]),
            "path": _prop("string", "Target .aprx path (for open/save_as) or parent folder path (for create)."),
            "name": _prop("string", "Project name when action is 'create'."),
        },
        ["action"],
    ),
    _tool(
        "arcgis_create_map_or_scene",
        "Project & View Management",
        "Create a new 2D Map, 3D Global Scene, or 3D Local Scene with an optional basemap and open its view pane.",
        {
            "name": _prop("string", "Name of the new Map or 3D Scene."),
            "view_type": _enum("Type of view to create (default Map2D).", ["Map2D", "GlobalScene3D", "LocalScene3D"]),
            "basemap": _enum(
                "Initial basemap (default Topographic).",
                ["Topographic", "Imagery", "Streets", "DarkGray", "LightGray", "Oceans", "Terrain", "OpenStreetMap", "None"],
            ),
            "open_pane": _prop("boolean", "Open and activate the newly created map/scene pane (default true)."),
        },
        ["name"],
    ),
    _tool(
        "arcgis_activate_view",
        "Project & View Management",
        "Open or focus a specific Map, 3D Scene, or Layout pane by name.",
        {
            "name": _prop("string", "Name of the Map, Scene, or Layout to activate."),
            "target_type": _enum("Target item type (default auto).", ["auto", "map", "layout"]),
        },
        ["name"],
    ),
    _tool(
        "arcgis_capture_view_screenshot",
        "Project & View Management",
        "Capture a PNG screenshot of the active Map, 3D Scene, or Layout view (optionally returning multimodal base64 image content for visual inspection).",
        {
            "target": _enum("Which view to capture (default active).", ["active", "map", "layout"]),
            "name": _prop("string", "Optional specific Map or Layout name."),
            "output_path": _prop("string", "Optional PNG file path (defaults to temp folder)."),
            "width": _prop("integer", "Width in pixels for map capture (default 1440)."),
            "height": _prop("integer", "Height in pixels for map capture (default 900)."),
            "resolution": _prop("integer", "DPI resolution (default 150)."),
            "return_base64": _prop("boolean", "Return inline MCP image content (default true)."),
        },
    ),
    # 2. 2D Navigation, Bookmarks & 3D Scene
    _tool(
        "arcgis_get_map_extent",
        "2D Navigation, Bookmarks & 3D Scene",
        "Get the current active map view extent (xmin, ymin, xmax, ymax), scale, rotation, and spatial reference WKID.",
        {},
    ),
    _tool(
        "arcgis_zoom_to_extent",
        "2D Navigation, Bookmarks & 3D Scene",
        "Zoom the active Map or 3D Scene to a layer, selected features, full map extent, or explicit bounding box coordinates.",
        {
            "layer_name": _prop("string", "Optional layer name to zoom to."),
            "selected_only": _prop("boolean", "Zoom only to selected features (default false)."),
            "full_extent": _prop("boolean", "Zoom to combined extent of all visible layers."),
            "xmin": _prop("number", "Minimum X coordinate."),
            "ymin": _prop("number", "Minimum Y coordinate."),
            "xmax": _prop("number", "Maximum X coordinate."),
            "ymax": _prop("number", "Maximum Y coordinate."),
            "wkid": _prop("integer", "Optional WKID of bounding box coordinates (e.g. 4326)."),
        },
    ),
    _tool(
        "arcgis_get_camera",
        "2D Navigation, Bookmarks & 3D Scene",
        "Get the active 2D/3D MapView Camera properties: X, Y, Z, Scale, Heading, Pitch, Roll, and WKID.",
        {},
    ),
    _tool(
        "arcgis_set_camera",
        "2D Navigation, Bookmarks & 3D Scene",
        "Position and tilt the active 2D Map or 3D Scene Camera (X, Y, Z altitude, Scale, Heading, Pitch, Roll).",
        {
            "x": _prop("number", "Camera X / Longitude."),
            "y": _prop("number", "Camera Y / Latitude."),
            "z": _prop("number", "Camera Z / Altitude."),
            "scale": _prop("number", "Map scale denominator."),
            "heading": _prop("number", "Compass heading in degrees."),
            "pitch": _prop("number", "3D camera tilt pitch in degrees (-90 = nadir, 0 = horizon)."),
            "roll": _prop("number", "Camera roll in degrees."),
            "wkid": _prop("integer", "Optional spatial reference WKID."),
            "duration_ms": _prop("integer", "Animation duration in milliseconds (default 500)."),
        },
    ),
    _tool(
        "arcgis_manage_bookmarks",
        "2D Navigation, Bookmarks & 3D Scene",
        "List, create, zoom to, or delete spatial bookmarks in a Map or 3D Scene.",
        {
            "action": _enum("Bookmark operation.", ["list", "create", "zoom", "delete"]),
            "bookmark_name": _prop("string", "Bookmark name (for create, zoom, delete)."),
            "map_name": _prop("string", "Optional target map name."),
        },
        ["action"],
    ),
    _tool(
        "arcgis_configure_3d_layer",
        "2D Navigation, Bookmarks & 3D Scene",
        "Configure 3D extrusion and elevation mode on a FeatureLayer.",
        {
            "layer_name": _prop("string", "Target FeatureLayer name."),
            "extrusion_type": _enum("3D extrusion mode.", ["None", "BaseHeight", "MinHeight", "MaxHeight", "Absolute"]),
            "extrusion_expression": _prop("string", "Height expression or constant, e.g. '[FLOORS] * 3.5'."),
            "elevation_mode": _enum("Surface elevation mode.", ["OnGround", "RelativeToGround", "AbsoluteHeight"]),
            "vertical_offset": _prop("number", "Optional vertical Z offset."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name"],
    ),
    # 3. Layers, Tables, TOC & Basemap
    _tool(
        "arcgis_list_layers",
        "Layers, Tables, TOC & Basemap",
        "List all layers, group layers, elevation surfaces, and standalone tables in a Map or 3D Scene.",
        {
            "map_name": _prop("string", "Optional Map/Scene name."),
            "include_counts": _prop("boolean", "Include total feature counts (default true)."),
        },
    ),
    _tool(
        "arcgis_add_layer",
        "Layers, Tables, TOC & Basemap",
        "Add a dataset (shapefile, FileGDB feature class, GeoPackage, raster, .lyrx, CSV/DBF table, or FeatureServer/WMS URL) to a Map.",
        {
            "source_path": _prop("string", "Full file path, geodatabase dataset path, or service URL."),
            "layer_name": _prop("string", "Optional custom display name."),
            "group_layer": _prop("string", "Optional target GroupLayer name."),
            "as_table": _prop("boolean", "Force adding as a StandaloneTable."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["source_path"],
    ),
    _tool(
        "arcgis_set_layer_visibility",
        "Layers, Tables, TOC & Basemap",
        "Show or hide a layer in the map by name.",
        {
            "layer_name": _prop("string", "Name of the layer."),
            "visible": _prop("boolean", "True to show, false to hide."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name", "visible"],
    ),
    _tool(
        "arcgis_set_layer_properties",
        "Layers, Tables, TOC & Basemap",
        "Configure layer properties: visibility, rename, transparency (0-100%), definition query, scale range, selectable, editable.",
        {
            "layer_name": _prop("string", "Target layer name."),
            "new_name": _prop("string", "Optional new display name."),
            "visible": _prop("boolean", "Optional visibility toggle."),
            "transparency": _prop("number", "Transparency percentage (0-100)."),
            "definition_query": _prop("string", "SQL WHERE definition query ('' to clear)."),
            "min_scale": _prop("number", "Minimum scale denominator."),
            "max_scale": _prop("number", "Maximum scale denominator."),
            "selectable": _prop("boolean", "Whether features can be selected."),
            "editable": _prop("boolean", "Whether layer is editable."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name"],
    ),
    _tool(
        "arcgis_manage_toc",
        "Layers, Tables, TOC & Basemap",
        "Organize Table of Contents: create group layers, reorder layers, move into group, or remove layers/tables.",
        {
            "action": _enum("TOC action.", ["create_group", "move_to_index", "move_to_group", "remove_layer", "remove_table"]),
            "layer_name": _prop("string", "Target layer or table name."),
            "group_name": _prop("string", "Group layer name."),
            "index": _prop("integer", "0-based TOC position index."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["action"],
    ),
    _tool(
        "arcgis_set_basemap",
        "Layers, Tables, TOC & Basemap",
        "Set or replace the Basemap of a Map or 3D Scene.",
        {
            "basemap": _enum(
                "Predefined basemap.",
                ["Topographic", "Imagery", "Streets", "DarkGray", "LightGray", "Oceans", "Terrain", "NationalGeographic", "OpenStreetMap", "None"],
            ),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["basemap"],
    ),
    # 4. Visualization, Symbology, Labels & CIM
    _tool(
        "arcgis_set_symbology",
        "Visualization, Symbology, Labels & CIM",
        "Apply single symbol, unique_values, graduated_colors, or graduated_symbols rendering to a FeatureLayer.",
        {
            "layer_name": _prop("string", "Target FeatureLayer name."),
            "renderer_type": _enum("Renderer mode.", ["single", "unique_values", "graduated_colors", "graduated_symbols"]),
            "field": _prop("string", "Attribute field name."),
            "second_field": _prop("string", "Optional second grouping field for unique_values."),
            "normalization_field": _prop("string", "Optional normalization denominator field."),
            "classification_method": _enum(
                "Classification method.",
                ["NaturalBreaks", "Quantile", "EqualInterval", "StandardDeviation", "GeometricalInterval"],
            ),
            "class_count": _prop("integer", "Number of classes (default 5)."),
            "color_ramp": _prop("string", "Color ramp search keyword, e.g. 'Viridis', 'Blues', 'YlOrRd'."),
            "color": _prop("string", "Hex color '#RRGGBB' for single symbol."),
            "outline_color": _prop("string", "Polygon outline hex color '#RRGGBB'."),
            "size": _prop("number", "Marker size or line/stroke width in points."),
            "min_symbol_size": _prop("number", "Min symbol size for graduated_symbols."),
            "max_symbol_size": _prop("number", "Max symbol size for graduated_symbols."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name", "renderer_type"],
    ),
    _tool(
        "arcgis_set_labels",
        "Visualization, Symbology, Labels & CIM",
        "Enable, disable, or style dynamic labels on a FeatureLayer using Arcade expressions, fonts, colors, and halos.",
        {
            "layer_name": _prop("string", "Target FeatureLayer name."),
            "visible": _prop("boolean", "Show or hide labels (default true)."),
            "expression": _prop("string", "Arcade label expression, e.g. '$feature.NAME'."),
            "field": _prop("string", "Simple field name to label."),
            "where_clause": _prop("string", "Optional SQL filter for labeled features."),
            "font_family": _prop("string", "Font family (default 'Segoe UI')."),
            "font_size": _prop("number", "Font size in points (default 9)."),
            "font_style": _enum("Font style.", ["Regular", "Bold", "Italic"]),
            "color": _prop("string", "Text color '#RRGGBB'."),
            "halo_color": _prop("string", "Optional halo color '#RRGGBB'."),
            "halo_size": _prop("number", "Halo size in points."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name"],
    ),
    _tool(
        "arcgis_get_cim",
        "Visualization, Symbology, Labels & CIM",
        "Inspect the raw Cartographic Information Model (CIM) JSON definition of any Layer, Map/Scene, or Layout.",
        {
            "target_type": _enum("CIM target object type.", ["layer", "map", "layout"]),
            "name": _prop("string", "Target object name."),
            "map_name": _prop("string", "Optional parent Map/Scene name."),
            "json_pointer": _prop("string", "Optional top-level CIM key (e.g. 'renderer', 'labelClasses', 'extrusion')."),
        },
        ["target_type"],
    ),
    _tool(
        "arcgis_set_cim",
        "Visualization, Symbology, Labels & CIM",
        "Modify any Layer, Map/Scene, or Layout via partial CIM JSON deep-merge patch or full CIM JSON replacement.",
        {
            "target_type": _enum("CIM target object type.", ["layer", "map", "layout"]),
            "name": _prop("string", "Target object name."),
            "map_name": _prop("string", "Optional parent Map/Scene name."),
            "cim_patch": _prop("object", "Partial JSON object deep-merged into existing CIM definition."),
            "full_cim_json": _prop("string", "Full replacement CIM JSON string."),
        },
        ["target_type"],
    ),
    # 5. Data Schema, Spatial Query & Editing
    _tool(
        "arcgis_describe_dataset",
        "Data Schema, Spatial Query & Editing",
        "Inspect full schema of a FeatureLayer or StandaloneTable: fields, types, domains, geometry type, CRS WKID, extent, row count.",
        {
            "name": _prop("string", "FeatureLayer or StandaloneTable name."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["name"],
    ),
    _tool(
        "arcgis_query_features",
        "Data Schema, Spatial Query & Editing",
        "Query rows/features with SQL WHERE, field projection, ORDER BY, pagination, geometry/centroid export, and summary statistics.",
        {
            "layer_name": _prop("string", "FeatureLayer or StandaloneTable name."),
            "where": _prop("string", "SQL WHERE clause (default '1=1')."),
            "fields": _arr("Optional list of field names."),
            "order_by": _prop("string", "Optional ORDER BY clause."),
            "limit": _prop("integer", "Max rows to return (default 50)."),
            "offset": _prop("integer", "Pagination row offset (default 0)."),
            "selected_only": _prop("boolean", "Query only selected features."),
            "include_geometry": _prop("boolean", "Include centroid and Esri JSON geometry."),
            "stats_field": _prop("string", "Optional numeric field for count/min/max/sum/mean statistics."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name"],
    ),
    _tool(
        "arcgis_select_features",
        "Data Schema, Spatial Query & Editing",
        "Select features by SQL WHERE query AND/OR spatial relationship against another layer.",
        {
            "layer_name": _prop("string", "Target FeatureLayer name."),
            "method": _enum("Selection method.", ["NEW", "ADD", "REMOVE", "SUBSET", "SWITCH", "CLEAR"]),
            "where": _prop("string", "SQL WHERE filter."),
            "spatial_rel": _enum(
                "Optional spatial relationship.",
                ["Intersects", "Contains", "Within", "Touches", "Crosses", "Overlaps", "EnvelopeIntersects"],
            ),
            "reference_layer": _prop("string", "Reference FeatureLayer driving spatial selection."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name"],
    ),
    _tool(
        "arcgis_edit_features",
        "Data Schema, Spatial Query & Editing",
        "Create, update, or delete features/rows inside an undoable ArcGIS Pro EditOperation transaction.",
        {
            "layer_name": _prop("string", "Target FeatureLayer or StandaloneTable name."),
            "operation": _enum("Editing operation.", ["create", "update", "delete"]),
            "features": _arr("For 'create': array of {attributes, geometry} objects.", "object"),
            "where": _prop("string", "For 'update'/'delete': SQL WHERE filter."),
            "object_ids": _arr("For 'update'/'delete': explicit ObjectIDs.", "integer"),
            "attributes": _prop("object", "For 'update': field-value dictionary."),
            "auto_save": _prop("boolean", "Commit edits immediately to disk (default false)."),
            "map_name": _prop("string", "Optional Map/Scene name."),
        },
        ["layer_name", "operation"],
    ),
    _tool(
        "arcgis_manage_edit_session",
        "Data Schema, Spatial Query & Editing",
        "Check unsaved edit status, save edits, discard edits, undo, or redo.",
        {
            "action": _enum("Edit session action.", ["status", "save", "discard", "undo", "redo"]),
        },
        ["action"],
    ),
    # 6. Geoprocessing, 3D/Spatial/Geostatistics & ArcPy
    _tool(
        "arcgis_run_geoprocessing",
        "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
        "Execute ANY ArcGIS Pro Geoprocessing tool across all toolboxes (analysis.*, management.*, 3d.*, sa.*, ga.*, ia.*, na.*, cartography.*, conversion.*, stpm.*) with environment settings.",
        {
            "tool_name": _prop("string", "Tool name, e.g. 'analysis.Buffer', '3d.Viewshed', 'sa.Slope', 'ga.EmpiricalBayesianKriging'."),
            "parameters": _arr("Ordered parameter values."),
            "environments": _prop("object", "Optional GP environment settings dict."),
            "add_outputs_to_map": _prop("boolean", "Add output datasets to active map (default true)."),
        },
        ["tool_name", "parameters"],
    ),
    _tool(
        "arcgis_search_gp_tools",
        "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
        "Search all installed ArcGIS Pro Geoprocessing toolboxes and tools by keyword.",
        {
            "keyword": _prop("string", "Search keyword, e.g. 'kriging', 'viewshed', 'watershed'."),
            "toolbox_alias": _prop("string", "Optional toolbox alias filter, e.g. '3d', 'sa', 'ga', 'analysis'."),
            "limit": _prop("integer", "Maximum tools to return (default 60)."),
        },
        ["keyword"],
    ),
    _tool(
        "arcgis_inspect_gp_tool",
        "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
        "Inspect exact parameter order, datatypes, required/optional flags, allowed values, and arcpy.Usage() syntax of any GP tool.",
        {
            "tool_name": _prop("string", "Tool name to inspect."),
        },
        ["tool_name"],
    ),
    _tool(
        "arcgis_execute_arcpy",
        "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
        "Execute custom Python / ArcPy code in-process (`arcpy.mp.ArcGISProject('CURRENT')`, `arcpy.sa`, `arcpy.ga`, `arcpy.ddd`, `numpy`, `pandas`) or via external propy.bat.",
        {
            "python_code": _prop("string", "Python / ArcPy script. Assign `result = ...` to return structured JSON."),
            "mode": _enum("Execution mode.", ["in_process", "external_propy"]),
            "timeout_seconds": _prop("integer", "Timeout in seconds for external_propy (default 300)."),
        },
        ["python_code"],
    ),
    # 7. Cartography, Layouts & Publication Export
    _tool(
        "arcgis_create_layout",
        "Cartography, Layouts & Publication Export",
        "Create a new ArcGIS Pro page Layout (A4/A3/A2/A1/A0/Letter/Legal/Tabloid or custom mm) in Portrait or Landscape.",
        {
            "name": _prop("string", "Name of the new layout."),
            "paper_size": _enum("Preset paper size.", ["A4", "A3", "A2", "A1", "A0", "LETTER", "LEGAL", "TABLOID", "CUSTOM"]),
            "orientation": _enum("Orientation.", ["LANDSCAPE", "PORTRAIT"]),
            "width_mm": _prop("number", "Custom width in millimeters."),
            "height_mm": _prop("number", "Custom height in millimeters."),
            "open_pane": _prop("boolean", "Open layout pane (default true)."),
        },
        ["name"],
    ),
    _tool(
        "arcgis_list_layout_elements",
        "Cartography, Layouts & Publication Export",
        "List all elements on a Layout with names, types, visibility, mm bounds, text, and MapFrame scale.",
        {
            "layout_name": _prop("string", "Layout name (default: active layout)."),
        },
    ),
    _tool(
        "arcgis_add_layout_element",
        "Cartography, Layouts & Publication Export",
        "Add cartographic elements to a Layout (map_frame, text, paragraph_text, rectangle, line, picture, north_arrow, scale_bar, legend).",
        {
            "layout_name": _prop("string", "Target layout name."),
            "element_type": _enum(
                "Element type.",
                ["map_frame", "text", "paragraph_text", "rectangle", "line", "picture", "north_arrow", "scale_bar", "legend"],
            ),
            "element_name": _prop("string", "Optional element name."),
            "xmin_mm": _prop("number", "Left X in mm."),
            "ymin_mm": _prop("number", "Bottom Y in mm."),
            "xmax_mm": _prop("number", "Right X in mm."),
            "ymax_mm": _prop("number", "Top Y in mm."),
            "text": _prop("string", "Text content."),
            "font_family": _prop("string", "Font family."),
            "font_size": _prop("number", "Font size in points."),
            "font_style": _enum("Font style.", ["Regular", "Bold", "Italic"]),
            "color": _prop("string", "Text or border color '#RRGGBB'."),
            "fill_color": _prop("string", "Rectangle fill color '#RRGGBB' or 'transparent'."),
            "stroke_width": _prop("number", "Border/line width in points."),
            "image_path": _prop("string", "Image path for picture element."),
            "map_name": _prop("string", "Map name for map_frame."),
            "zoom_layer": _prop("string", "Optional layer name to zoom map_frame to."),
            "map_scale": _prop("number", "Optional explicit scale denominator for map_frame."),
            "map_frame_name": _prop("string", "Target MapFrame name for map surrounds."),
            "style_query": _prop("string", "Optional style item search keyword."),
        },
        ["element_type", "xmin_mm", "ymin_mm"],
    ),
    _tool(
        "arcgis_modify_layout_element",
        "Cartography, Layouts & Publication Export",
        "Move, resize, rename, toggle visibility, update text, set MapFrame scale/zoom, or delete an element on a Layout.",
        {
            "layout_name": _prop("string", "Target layout name."),
            "element_name": _prop("string", "Existing element name."),
            "action": _enum("Action.", ["update", "delete"]),
            "new_name": _prop("string", "New element name."),
            "visible": _prop("boolean", "Visibility flag."),
            "xmin_mm": _prop("number", "New left X in mm."),
            "ymin_mm": _prop("number", "New bottom Y in mm."),
            "width_mm": _prop("number", "New width in mm."),
            "height_mm": _prop("number", "New height in mm."),
            "text": _prop("string", "Updated text string."),
            "map_scale": _prop("number", "Updated MapFrame scale denominator."),
            "zoom_layer": _prop("string", "Layer to zoom MapFrame camera to."),
        },
        ["element_name"],
    ),
    _tool(
        "arcgis_export_map",
        "Cartography, Layouts & Publication Export",
        "Export the active 2D Map or 3D Scene view to PNG, JPEG, PDF, SVG, or TIFF.",
        {
            "output_path": _prop("string", "Output file path."),
            "width": _prop("integer", "Width in pixels (default 1920)."),
            "height": _prop("integer", "Height in pixels (default 1080)."),
            "resolution": _prop("integer", "DPI resolution (default 200)."),
        },
        ["output_path"],
    ),
    _tool(
        "arcgis_export_layout",
        "Cartography, Layouts & Publication Export",
        "Export a Layout to publication-quality PDF, PNG, JPEG, SVG, or TIFF.",
        {
            "layout_name": _prop("string", "Layout name (default: active layout)."),
            "output_path": _prop("string", "Output file path."),
            "resolution": _prop("integer", "DPI resolution (default 300)."),
            "embed_fonts": _prop("boolean", "Embed fonts in PDF/SVG (default true)."),
        },
        ["output_path"],
    ),
    # 8. Catalog Pane, @ Mentions & ArcGIS Notebooks
    _tool(
        "arcgis_catalog_items",
        "Catalog Pane, @ Mentions & ArcGIS Notebooks",
        "Browse or search ArcGIS Pro Catalog Pane connections: File Geodatabases (.gdb), Enterprise Databases (.sde), GeoPackages, Folder Connections, feature classes/tables, ArcGIS Notebooks (.ipynb), and scripts (.py/.pyt).",
        {
            "query": _prop("string", "Optional fuzzy filter or @mention token."),
            "include_gdb_contents": _prop("boolean", "Enumerate datasets inside connected Geodatabases (default true)."),
            "include_folder_files": _prop("boolean", "Scan GIS & script files inside connected folders (default true)."),
            "limit": _prop("integer", "Maximum items per section (default 100)."),
        },
    ),
    _tool(
        "arcgis_catalog_connect",
        "Catalog Pane, @ Mentions & ArcGIS Notebooks",
        "Connect a folder, database (.gdb, .sde, .gpkg), toolbox, or ArcGIS Notebook (.ipynb) into ArcGIS Pro's Catalog Pane, or add dataset to active Map.",
        {
            "path": _prop("string", "Full path to folder, .gdb, .sde, dataset, toolbox, or .ipynb."),
            "add_to_map": _prop("boolean", "Also add dataset to active Map/Scene (default false)."),
            "group_layer": _prop("string", "Optional GroupLayer name."),
        },
        ["path"],
    ),
    _tool(
        "arcgis_open_notebook_in_pro",
        "Catalog Pane, @ Mentions & ArcGIS Notebooks",
        "Register an ArcGIS Notebook (.ipynb) in Project Catalog and open it directly in ArcGIS Pro's Notebook UI pane.",
        {
            "notebook_path": _prop("string", "Full path to the .ipynb ArcGIS Notebook file."),
        },
        ["notebook_path"],
    ),
    _tool(
        "arcgis_check_license_info",
        "Catalog Pane, @ Mentions & ArcGIS Notebooks",
        "Check active ArcGIS Pro license level (Basic/Standard/Advanced) and extension availability.",
        {},
    ),
    # 9. Meta & Automation
    _tool(
        "arcgis_list_tool_categories",
        "Meta & Automation",
        "List all available ArcGIS Pro MCP tool categories and their tools.",
        {"category": _prop("string", "Optional category filter.")},
    ),
    _tool(
        "arcgis_batch_execute",
        "Meta & Automation",
        "Execute an ordered sequence of ArcGIS Pro MCP tool calls in one batch request.",
        {
            "steps": _arr("Array of {tool, arguments, label} step objects.", "object"),
            "stop_on_error": _prop("boolean", "Stop immediately if any step fails (default true)."),
        },
        ["steps"],
    ),
]

FALLBACK_RESOURCES: List[Dict[str, Any]] = [
    {
        "uri": "arcgis://project/info",
        "name": "Active Project Summary",
        "mimeType": "application/json",
        "description": "Current ArcGIS Pro project metadata, maps, scenes, layouts, styles, and geodatabases.",
    },
    {
        "uri": "arcgis://map/active/layers",
        "name": "Active Map Layer Tree",
        "mimeType": "application/json",
        "description": "All layers, group layers, and standalone tables in the active Map or 3D Scene.",
    },
    {
        "uri": "arcgis://map/active/camera",
        "name": "Active Map Extent & 3D Camera",
        "mimeType": "application/json",
        "description": "Current map extent, scale, CRS WKID, and 3D camera heading/pitch/z.",
    },
    {
        "uri": "arcgis://layouts/list",
        "name": "Project Layouts & Elements",
        "mimeType": "application/json",
        "description": "All layouts in the project and their cartographic elements.",
    },
    {
        "uri": "arcgis://guide/capabilities",
        "name": "ArcGIS Pro MCP Reference Guide",
        "mimeType": "text/markdown",
        "description": "Cheat-sheet for toolboxes (Analysis, 3D, Spatial, Geostatistics), CIM JSON patching, ArcPy in-process scripts, and mm layout design.",
    },
]

FALLBACK_PROMPTS: List[Dict[str, Any]] = [
    {
        "name": "make_publication_layout",
        "description": "Design a complete publication-grade cartographic map layout (neatline, map frame, title block, legend, north arrow, scale bar, visual QA screenshot, and PDF export).",
        "arguments": [
            {"name": "title", "description": "Map title shown on the layout.", "required": True},
            {"name": "paper_size", "description": "A4 or A3 (default A4).", "required": False},
            {"name": "orientation", "description": "LANDSCAPE or PORTRAIT (default LANDSCAPE).", "required": False},
            {"name": "output_pdf", "description": "Target PDF output path.", "required": False},
        ],
    },
    {
        "name": "spatial_and_3d_analysis",
        "description": "Run an end-to-end spatial, 3D, or geostatistical analysis workflow with GP parameter introspection, environment CRS/mask control, symbology, and validation.",
        "arguments": [
            {"name": "goal", "description": "Analysis objective (e.g. flood buffer, 3D viewshed, kriging interpolation).", "required": True}
        ],
    },
    {
        "name": "3d_scene_extrusion",
        "description": "Visualize building/parcel/terrain data in a 3D Local/Global Scene with attribute-driven extrusion and tilted 3D camera export.",
        "arguments": [
            {"name": "layer_name", "description": "Feature layer to extrude in 3D.", "required": True},
            {"name": "height_expression", "description": "Height expression, e.g. '[FLOORS] * 3.5'.", "required": True},
        ],
    },
]

OFFLINE_GUIDE_MARKDOWN = """# ArcGIS Pro MCP v2.0 — Complete Capability Guide

1. **Geoprocessing (`arcgis_search_gp_tools`, `arcgis_inspect_gp_tool`, `arcgis_run_geoprocessing`)**:
   Supports all installed toolboxes: `analysis.*`, `management.*`, `3d.*`, `sa.*`, `ga.*`, `ia.*`, `na.*`, `cartography.*`, `conversion.*`, `stpm.*`.
2. **Live In-Process ArcPy (`arcgis_execute_arcpy`)**:
   Executes Python directly inside `ArcGISPro.exe` with `aprx = arcpy.mp.ArcGISProject("CURRENT")`.
3. **Direct CIM Engine (`arcgis_get_cim`, `arcgis_set_cim`)**:
   Reads or patches raw Cartographic Information Model JSON for any Layer, Map/Scene, or Layout.
4. **Publication Layouts & Multimodal Visual QA (`arcgis_create_layout`, `arcgis_add_layout_element`, `arcgis_capture_view_screenshot`)**:
   Build ISO/ANSI layouts in mm coordinates and visually inspect the rendered screenshot before exporting PDF.
"""
