"""
Ultra-Token-Efficient Compact Router & '/' Slash Command Engine for ArcGIS Pro MCP v3.0.

Reduces MCP `tools/list` context token footprint by ~92% (6 compact router tools
instead of 42 verbose flat schemas) while retaining 100% access to every live
ArcGIS Pro SDK/CIM/GP tool, Headless Dual-Engine GIS (ArcPy + Open-Source),
'@' Catalog/GDB/Folder mentions, '/' slash commands, and ArcGIS Notebooks (.ipynb).
"""

from __future__ import annotations

import json
import shlex
from pathlib import Path
from typing import Any, Callable, Dict, List, Optional

from at_resolver import CatalogResolver
from headless_engine import detect_opensource_capabilities, execute_dual_engine, find_propy_bat
from notebook_manager import handle_notebook_operation
from tool_catalog import FALLBACK_TOOLS

# Short ergonomic aliases -> canonical C# Add-In tool names
TOOL_ALIASES: Dict[str, str] = {
    "project.info": "arcgis_get_project_info",
    "project.manage": "arcgis_manage_project",
    "view.create": "arcgis_create_map_or_scene",
    "view.activate": "arcgis_activate_view",
    "view.screenshot": "arcgis_capture_view_screenshot",
    "screenshot": "arcgis_capture_view_screenshot",
    "map.extent": "arcgis_get_map_extent",
    "map.zoom": "arcgis_zoom_to_extent",
    "camera.get": "arcgis_get_camera",
    "camera.set": "arcgis_set_camera",
    "bookmarks": "arcgis_manage_bookmarks",
    "3d.extrude": "arcgis_configure_3d_layer",
    "layers": "arcgis_list_layers",
    "layer.list": "arcgis_list_layers",
    "layer.add": "arcgis_add_layer",
    "layer.visibility": "arcgis_set_layer_visibility",
    "layer.props": "arcgis_set_layer_properties",
    "toc": "arcgis_manage_toc",
    "basemap": "arcgis_set_basemap",
    "symbology": "arcgis_set_symbology",
    "labels": "arcgis_set_labels",
    "cim.get": "arcgis_get_cim",
    "cim.set": "arcgis_set_cim",
    "schema": "arcgis_describe_dataset",
    "query": "arcgis_query_features",
    "select": "arcgis_select_features",
    "edit": "arcgis_edit_features",
    "edit.session": "arcgis_manage_edit_session",
    "gp.run": "arcgis_run_geoprocessing",
    "gp.search": "arcgis_search_gp_tools",
    "gp.inspect": "arcgis_inspect_gp_tool",
    "arcpy": "arcgis_execute_arcpy",
    "layout.create": "arcgis_create_layout",
    "layout.elements": "arcgis_list_layout_elements",
    "layout.add": "arcgis_add_layout_element",
    "layout.modify": "arcgis_modify_layout_element",
    "map.export": "arcgis_export_map",
    "layout.export": "arcgis_export_layout",
    "catalog.items": "arcgis_catalog_items",
    "catalog.connect": "arcgis_catalog_connect",
    "notebook.open_pro": "arcgis_open_notebook_in_pro",
    "license.info": "arcgis_check_license_info",
    "batch": "arcgis_batch_execute",
}

COMPACT_TOOLS: List[Dict[str, Any]] = [
    {
        "name": "arcgis_hub",
        "description": "Token-saving gateway to all 42 live ArcGIS Pro tools (2D/3D scenes, symbology, labels, CIM JSON, editing, GP toolboxes, in-process ArcPy, screenshots). Use op='help' to browse tools, op='schema' to inspect 1 tool's args, op='call' to execute, or op='batch' for multi-step pipelines. Supports @mentions.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "op": {"type": "string", "enum": ["help", "schema", "call", "batch"]},
                "tool": {"type": "string", "description": "Tool name or short alias (e.g. 'layers', 'symbology', '3d.extrude', 'cim.set', 'gp.inspect', 'gp.run', 'arcpy', 'screenshot') or category filter for op='help'."},
                "args": {"type": "object", "description": "Tool arguments for op='call' (@layer/..., @gdb/..., @catalog/... auto-resolved)."},
                "steps": {"type": "array", "items": {"type": "object"}, "description": "Ordered [{tool, arguments}] steps for op='batch'."},
            },
            "required": ["op"],
        },
    },
    {
        "name": "arcgis_catalog",
        "description": "Browse, fuzzy-search, inspect, connect, or add datasets, databases (.gdb, .sde, .gpkg), and folders from ArcGIS Pro Catalog Pane & workspace using '@' mentions (like @gdb/Persil, @db/city.gpkg/roads, @folder/Data/dem.tif, @notebook/analysis.ipynb).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "op": {"type": "string", "enum": ["search", "inspect", "add", "connect"]},
                "target": {"type": "string", "description": "Search keyword or @mention / file path."},
                "group_layer": {"type": "string", "description": "Optional target GroupLayer when op='add'."},
            },
            "required": ["op"],
        },
    },
    {
        "name": "arcgis_headless",
        "description": "Headless Dual-Engine GIS processor (runs without UI freeze or even without ArcGIS Pro open!). Auto-routes between ArcPy and Open-Source Python GIS (GeoPandas/Shapely/PyProj/NumPy/Rasterio) when headless or when optional ArcGIS extensions aren't licensed.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "op": {
                    "type": "string",
                    "enum": [
                        "inspect",
                        "buffer",
                        "clip",
                        "intersect",
                        "union",
                        "difference",
                        "dissolve",
                        "spatial_join",
                        "nearest_join",
                        "reproject",
                        "centroid",
                        "convex_hull",
                        "voronoi",
                        "simplify",
                        "query_filter",
                        "calculate_field",
                        "idw",
                        "kriging",
                        "terrain",
                        "viewshed",
                        "custom_python",
                        "capabilities",
                    ],
                },
                "engine": {"type": "string", "enum": ["auto", "arcpy", "opensource"]},
                "input_path": {"type": "string", "description": "Input dataset path or @mention (e.g. '@catalog/roads.shp', '@db/city.gpkg/points')."},
                "output_path": {"type": "string", "description": "Output dataset path or @out/... (.gpkg, .shp, .geojson, .asc, .tif)."},
                "params": {"type": "object", "description": "Operation parameters (e.g. {distance: 100, overlay_path: '@...', value_field: 'rain', derivative: 'slope', python_code: '...'})."},
                "add_to_map": {"type": "boolean", "description": "Add output layer to open ArcGIS Pro map (default false)."},
            },
            "required": ["op"],
        },
    },
    {
        "name": "arcgis_notebook",
        "description": "Connect to, create, read, write/edit cells, and execute ArcGIS Notebooks (.ipynb) & Python scripts (.py/.pyt). Saves execution outputs directly into .ipynb cells and can open the notebook in ArcGIS Pro UI.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "op": {
                    "type": "string",
                    "enum": [
                        "list",
                        "read",
                        "create",
                        "append_cell",
                        "insert_cell",
                        "edit_cell",
                        "delete_cell",
                        "run_cell",
                        "run_all",
                        "open_in_pro",
                        "write_script",
                        "patch_script",
                        "run_script",
                    ],
                },
                "path": {"type": "string", "description": "Path or @notebook/<name.ipynb> / @script/<name.py>."},
                "cell_index": {"type": "integer", "description": "0-based cell index."},
                "cell_type": {"type": "string", "enum": ["code", "markdown"]},
                "code": {"type": "string", "description": "Cell source or Python script content."},
                "backend": {"type": "string", "enum": ["auto", "pro_live", "propy_headless", "opensource"]},
                "params": {"type": "object", "description": "Extra options (title, cells, open_in_pro, full, target_text, replacement_text)."},
            },
            "required": ["op"],
        },
    },
    {
        "name": "arcgis_layout",
        "description": "Build, inspect, visually verify (multimodal PNG), and export ArcGIS Pro Layouts. op='quick_layout' creates a complete publication layout (neatline, map frame, sidebar, title, legend, north arrow, scale bar) in 1 call!",
        "inputSchema": {
            "type": "object",
            "properties": {
                "op": {"type": "string", "enum": ["quick_layout", "create", "elements", "add", "modify", "preview", "export"]},
                "layout_name": {"type": "string"},
                "paper_size": {"type": "string", "enum": ["A4", "A3", "A2", "A1", "A0", "LETTER", "TABLOID"]},
                "orientation": {"type": "string", "enum": ["LANDSCAPE", "PORTRAIT"]},
                "title": {"type": "string"},
                "output_path": {"type": "string"},
                "params": {"type": "object", "description": "Element or export parameters."},
            },
            "required": ["op"],
        },
    },
    {
        "name": "arcgis_slash",
        "description": "Execute Antigravity-style '/' commands with '@' mentions, e.g. '/status', '/search banjir', '/add @gdb/Persil', '/inspect @city.gpkg/roads', '/buffer @roads.shp 100 @out/buf.gpkg', '/notebook new @analysis.ipynb'.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "command": {"type": "string", "description": "Slash command string starting with '/'."}
            },
            "required": ["command"],
        },
    },
]

SLASH_PROMPTS: List[Dict[str, Any]] = [
    {
        "name": "add",
        "description": "Add a dataset, database (.gdb/.sde/.gpkg) layer, or folder file to ArcGIS Pro using @mentions.",
        "arguments": [{"name": "target", "description": "@mention or path, e.g. @gdb/Persil or @catalog/roads.shp", "required": True}],
    },
    {
        "name": "catalog",
        "description": "Search & inspect ArcGIS Pro Catalog Pane databases, folders, layers, and workspace files.",
        "arguments": [{"name": "query", "description": "Filter keyword or @mention", "required": False}],
    },
    {
        "name": "headless",
        "description": "Run GIS spatial/3D/geostatistical analysis headlessly via ArcPy or Open-Source Python fallback.",
        "arguments": [
            {"name": "task", "description": "Analysis task description", "required": True},
            {"name": "inputs", "description": "@mentions of input datasets", "required": False},
        ],
    },
    {
        "name": "notebook",
        "description": "Connect to an ArcGIS Notebook (.ipynb) or Python script (.py) and write + run GIS code inside it.",
        "arguments": [
            {"name": "notebook", "description": "@notebook/name.ipynb or @script/name.py", "required": True},
            {"name": "goal", "description": "What code/analysis to write and execute", "required": True},
        ],
    },
    {
        "name": "layout",
        "description": "Build a publication-ready cartographic layout in 1 batch call, visually inspect it, and export PDF.",
        "arguments": [
            {"name": "title", "description": "Map title", "required": True},
            {"name": "paper_size", "description": "A4 or A3 (default A4)", "required": False},
            {"name": "output_pdf", "description": "Output PDF path", "required": False},
        ],
    },
]


def compact_json(data: Any) -> str:
    """Token-efficient single-line JSON serializer stripping None values."""
    def clean(v: Any) -> Any:
        if isinstance(v, dict):
            return {k: clean(val) for k, val in v.items() if val is not None}
        if isinstance(v, list):
            return [clean(x) for x in v]
        return v

    return json.dumps(clean(data), separators=(",", ":"), ensure_ascii=False)


def mcp_text(data: Any, is_error: bool = False) -> Dict[str, Any]:
    txt = data if isinstance(data, str) else compact_json(data)
    return {"content": [{"type": "text", "text": txt}], "isError": is_error}


def resolve_tool_name(name_or_alias: str) -> str:
    key = name_or_alias.strip()
    return TOOL_ALIASES.get(key.lower(), key)


def build_quick_layout_steps(
    layout_name: str,
    paper_size: str,
    orientation: str,
    title: str,
    subtitle: str = "",
    logo_path: str = "",
    map_name: str = "",
    map_scale: Optional[float] = None,
) -> List[Dict[str, Any]]:
    paper = paper_size.upper()
    orient = orientation.upper()
    sizes = {"A4": (210.0, 297.0), "A3": (297.0, 420.0), "A2": (420.0, 594.0), "LETTER": (215.9, 279.4), "TABLOID": (279.4, 431.8)}
    w, h = sizes.get(paper, (210.0, 297.0))
    if orient == "LANDSCAPE" and w < h:
        w, h = h, w
    elif orient == "PORTRAIT" and w > h:
        w, h = h, w

    m = 10.0  # margin mm
    if orient == "LANDSCAPE":
        mf_xmax = round(w * 0.72, 1)
        sb_xmin = round(mf_xmax + 4.0, 1)
        sb_xmax = round(w - m, 1)
        steps: List[Dict[str, Any]] = [
            {"tool": "arcgis_create_layout", "arguments": {"name": layout_name, "paper_size": paper, "orientation": orient}},
            {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "rectangle", "element_name": "Outer_Neatline", "xmin_mm": m - 2, "ymin_mm": m - 2, "xmax_mm": w - m + 2, "ymax_mm": h - m + 2, "fill_color": "transparent", "color": "#1F2937", "stroke_width": 1.5}},
            {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "map_frame", "element_name": "Main_Map_Frame", "xmin_mm": m, "ymin_mm": m, "xmax_mm": mf_xmax, "ymax_mm": h - m, **({"map_name": map_name} if map_name else {}), **({"map_scale": map_scale} if map_scale else {})}},
            {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "rectangle", "element_name": "Sidebar_Frame", "xmin_mm": sb_xmin, "ymin_mm": m, "xmax_mm": sb_xmax, "ymax_mm": h - m, "fill_color": "transparent", "color": "#374151", "stroke_width": 1.0}},
            {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "paragraph_text", "element_name": "Title_Text", "xmin_mm": sb_xmin + 4, "ymin_mm": h - m - 26, "xmax_mm": sb_xmax - 4, "ymax_mm": h - m - 4, "text": title, "font_size": 14, "font_style": "Bold"}},
        ]
        if subtitle:
            steps.append({"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "paragraph_text", "element_name": "Subtitle_Text", "xmin_mm": sb_xmin + 4, "ymin_mm": h - m - 40, "xmax_mm": sb_xmax - 4, "ymax_mm": h - m - 27, "text": subtitle, "font_size": 9}})
        if logo_path:
            steps.append({"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "picture", "element_name": "Logo", "xmin_mm": sb_xmax - 24, "ymin_mm": h - m - 24, "xmax_mm": sb_xmax - 4, "ymax_mm": h - m - 4, "image_path": logo_path}})
        steps.extend(
            [
                {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "north_arrow", "element_name": "North_Arrow", "xmin_mm": sb_xmin + 4, "ymin_mm": h - m - 62, "xmax_mm": sb_xmin + 22, "ymax_mm": h - m - 42, "map_frame_name": "Main_Map_Frame"}},
                {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "legend", "element_name": "Legend", "xmin_mm": sb_xmin + 4, "ymin_mm": m + 24, "xmax_mm": sb_xmax - 4, "ymax_mm": h - m - 66, "map_frame_name": "Main_Map_Frame"}},
                {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "scale_bar", "element_name": "Scale_Bar", "xmin_mm": sb_xmin + 4, "ymin_mm": m + 6, "xmax_mm": sb_xmax - 4, "ymax_mm": m + 18, "map_frame_name": "Main_Map_Frame"}},
            ]
        )
        return steps

    # Portrait layout: header on top, map in center, legend/scalebar/north arrow at bottom
    mf_ymin = round(m + 48.0, 1)
    mf_ymax = round(h - m - 24.0, 1)
    return [
        {"tool": "arcgis_create_layout", "arguments": {"name": layout_name, "paper_size": paper, "orientation": orient}},
        {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "rectangle", "element_name": "Outer_Neatline", "xmin_mm": m - 2, "ymin_mm": m - 2, "xmax_mm": w - m + 2, "ymax_mm": h - m + 2, "fill_color": "transparent", "color": "#1F2937", "stroke_width": 1.5}},
        {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "paragraph_text", "element_name": "Title_Text", "xmin_mm": m, "ymin_mm": mf_ymax + 4, "xmax_mm": w - m, "ymax_mm": h - m, "text": title, "font_size": 15, "font_style": "Bold"}},
        {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "map_frame", "element_name": "Main_Map_Frame", "xmin_mm": m, "ymin_mm": mf_ymin, "xmax_mm": w - m, "ymax_mm": mf_ymax}},
        {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "legend", "element_name": "Legend", "xmin_mm": m, "ymin_mm": m, "xmax_mm": w * 0.62, "ymax_mm": mf_ymin - 4, "map_frame_name": "Main_Map_Frame"}},
        {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "north_arrow", "element_name": "North_Arrow", "xmin_mm": w - m - 20, "ymin_mm": m + 18, "xmax_mm": w - m, "ymax_mm": mf_ymin - 4, "map_frame_name": "Main_Map_Frame"}},
        {"tool": "arcgis_add_layout_element", "arguments": {"layout_name": layout_name, "element_type": "scale_bar", "element_name": "Scale_Bar", "xmin_mm": w * 0.65, "ymin_mm": m + 2, "xmax_mm": w - m, "ymax_mm": m + 14, "map_frame_name": "Main_Map_Frame"}},
    ]


class CompactMcpRouter:
    def __init__(
        self,
        resolver: CatalogResolver,
        bridge_caller: Callable[[str, Dict[str, Any]], Dict[str, Any]],
    ):
        self.resolver = resolver
        self.bridge_caller = bridge_caller
        self._tool_map = {t["name"]: t for t in FALLBACK_TOOLS}

    def execute_tool(self, name: str, raw_args: Dict[str, Any]) -> Dict[str, Any]:
        try:
            if name == "arcgis_hub":
                return self._handle_hub(raw_args)
            if name == "arcgis_catalog":
                return self._handle_catalog(raw_args)
            if name == "arcgis_headless":
                return self._handle_headless(raw_args)
            if name == "arcgis_notebook":
                return self._handle_notebook(raw_args)
            if name == "arcgis_layout":
                return self._handle_layout(raw_args)
            if name == "arcgis_slash":
                return self._handle_slash(raw_args.get("command", ""))

            # Also support direct invocation of any of the 42 canonical C# tools (with @resolution!)
            canonical = resolve_tool_name(name)
            resolved_args = self.resolver.resolve_in_structure(raw_args, self.bridge_caller)
            return self.bridge_caller(canonical, resolved_args)
        except Exception as exc:
            return mcp_text({"error": str(exc), "tool": name}, is_error=True)

    def _handle_hub(self, args: Dict[str, Any]) -> Dict[str, Any]:
        op = (args.get("op") or "help").lower()
        target = args.get("tool") or ""

        if op == "help":
            filt = target.lower()
            cats: Dict[str, List[str]] = {}
            for t in FALLBACK_TOOLS:
                desc = t["description"]
                cat = desc[1 : desc.find("]")] if desc.startswith("[") and "]" in desc else "General"
                if filt and filt not in cat.lower() and filt not in t["name"].lower() and filt not in desc.lower():
                    continue
                cats.setdefault(cat, []).append(t["name"])
            return mcp_text({"totalTools": len(FALLBACK_TOOLS), "aliases": list(TOOL_ALIASES.keys()), "categories": cats})

        if op == "schema":
            canonical = resolve_tool_name(target)
            schema = self._tool_map.get(canonical)
            if not schema:
                return mcp_text(f"Unknown tool '{target}'. Call arcgis_hub(op='help').", is_error=True)
            return mcp_text(schema)

        if op == "batch":
            steps = self.resolver.resolve_in_structure(args.get("steps") or [], self.bridge_caller)
            for s in steps:
                if isinstance(s, dict) and "tool" in s:
                    s["tool"] = resolve_tool_name(str(s["tool"]))
            return self.bridge_caller("arcgis_batch_execute", {"steps": steps, "stop_on_error": args.get("stop_on_error", True)})

        if op == "call":
            if not target:
                raise ValueError("Missing 'tool' name or alias for arcgis_hub(op='call').")
            canonical = resolve_tool_name(target)
            call_args = self.resolver.resolve_in_structure(args.get("args") or {}, self.bridge_caller)
            return self.bridge_caller(canonical, call_args)

        raise ValueError(f"Unsupported arcgis_hub op '{op}'.")

    def _handle_catalog(self, args: Dict[str, Any]) -> Dict[str, Any]:
        op = (args.get("op") or "search").lower()
        target = args.get("target") or ""

        if op == "search":
            return mcp_text(self.resolver.search_catalog(query=target, bridge_caller=self.bridge_caller))

        resolved = self.resolver.resolve_token(target, self.bridge_caller) if target.startswith("@") else target
        if not resolved:
            raise ValueError("Missing 'target' path or @mention.")

        if op == "inspect":
            # Headless fast inspect first; fall back to live bridge describe_dataset if it's an active map layer name
            base_file = resolved.split("|layer=")[0]
            if Path(base_file).exists() and not base_file.lower().endswith(".gdb"):
                res = execute_dual_engine("inspect", {"input_path": resolved}, engine="opensource")
                return mcp_text(res)
            return self.bridge_caller("arcgis_describe_dataset", {"name": resolved})

        if op == "add":
            raw_source = resolved.split("|layer=")[0]
            return self.bridge_caller(
                "arcgis_add_layer",
                {
                    "source_path": raw_source,
                    **({"group_layer": args["group_layer"]} if args.get("group_layer") else {}),
                },
            )

        if op == "connect":
            return self.bridge_caller(
                "arcgis_catalog_connect",
                {
                    "path": resolved.split("|layer=")[0],
                    "add_to_map": bool(args.get("add_to_map", False)),
                    **({"group_layer": args["group_layer"]} if args.get("group_layer") else {}),
                },
            )

        raise ValueError(f"Unsupported arcgis_catalog op '{op}'.")

    def _handle_headless(self, args: Dict[str, Any]) -> Dict[str, Any]:
        op = (args.get("op") or "capabilities").lower()
        if op == "capabilities":
            return mcp_text(
                {
                    "propyAvailable": find_propy_bat() is not None,
                    "openSourceLibraries": detect_opensource_capabilities(),
                }
            )

        merged_params: Dict[str, Any] = dict(args.get("params") or {})
        if args.get("input_path"):
            merged_params["input_path"] = args["input_path"]
        if args.get("output_path"):
            merged_params["output_path"] = args["output_path"]
        if "add_to_map" in args:
            merged_params["add_to_map"] = bool(args["add_to_map"])

        resolved_params = self.resolver.resolve_in_structure(merged_params, self.bridge_caller)
        data = execute_dual_engine(
            operation=op,
            params=resolved_params,
            engine=args.get("engine", "auto"),
            bridge_caller=self.bridge_caller,
        )
        return mcp_text(data)

    def _handle_notebook(self, args: Dict[str, Any]) -> Dict[str, Any]:
        op = args["op"]
        merged: Dict[str, Any] = dict(args.get("params") or {})
        for k in ("path", "cell_index", "cell_type", "code", "backend"):
            if args.get(k) is not None:
                merged[k] = args[k]
        if merged.get("path"):
            p = str(merged["path"])
            if p.startswith("@"):
                merged["path"] = self.resolver.resolve_token(p, self.bridge_caller)

        data = handle_notebook_operation(
            op=op,
            params=merged,
            search_roots=self.resolver.roots,
            bridge_caller=self.bridge_caller,
        )
        return mcp_text(data)

    def _handle_layout(self, args: Dict[str, Any]) -> Dict[str, Any]:
        op = args["op"].lower()
        p = self.resolver.resolve_in_structure(dict(args.get("params") or {}), self.bridge_caller)
        lyt_name = args.get("layout_name") or p.get("layout_name") or "Layout_MCP"

        if op == "quick_layout":
            steps = build_quick_layout_steps(
                layout_name=lyt_name,
                paper_size=args.get("paper_size") or p.get("paper_size") or "A4",
                orientation=args.get("orientation") or p.get("orientation") or "LANDSCAPE",
                title=args.get("title") or p.get("title") or lyt_name.replace("_", " "),
                subtitle=p.get("subtitle", ""),
                logo_path=p.get("logo_path", ""),
                map_name=p.get("map_name", ""),
                map_scale=p.get("map_scale"),
            )
            if args.get("output_path"):
                steps.append(
                    {
                        "tool": "arcgis_export_layout",
                        "arguments": {"layout_name": lyt_name, "output_path": self.resolver.resolve_token(args["output_path"], self.bridge_caller)},
                    }
                )
            return self.bridge_caller("arcgis_batch_execute", {"steps": steps, "stop_on_error": True})

        if op == "create":
            return self.bridge_caller(
                "arcgis_create_layout",
                {
                    "name": lyt_name,
                    "paper_size": args.get("paper_size", "A4"),
                    "orientation": args.get("orientation", "LANDSCAPE"),
                    **p,
                },
            )
        if op == "elements":
            return self.bridge_caller("arcgis_list_layout_elements", {"layout_name": lyt_name})
        if op == "add":
            return self.bridge_caller("arcgis_add_layout_element", {"layout_name": lyt_name, **p})
        if op == "modify":
            return self.bridge_caller("arcgis_modify_layout_element", {"layout_name": lyt_name, **p})
        if op == "preview":
            return self.bridge_caller("arcgis_capture_view_screenshot", {"target": "layout", "name": lyt_name, "return_base64": True, **p})
        if op == "export":
            out = self.resolver.resolve_token(args.get("output_path") or p["output_path"], self.bridge_caller)
            return self.bridge_caller("arcgis_export_layout", {"layout_name": lyt_name, "output_path": out, **p})

        raise ValueError(f"Unsupported arcgis_layout op '{op}'.")

    def _handle_slash(self, cmd_line: str) -> Dict[str, Any]:
        tokens = shlex.split(cmd_line.strip())
        if not tokens:
            raise ValueError("Empty slash command.")
        verb = tokens[0].lstrip("/").lower()
        rest = tokens[1:]

        if verb in ("status", "caps", "capabilities"):
            return self._handle_headless({"op": "capabilities"})

        if verb in ("search", "catalog", "ls"):
            q = rest[0] if rest else ""
            return self._handle_catalog({"op": "search", "target": q})

        if verb == "inspect" and rest:
            return self._handle_catalog({"op": "inspect", "target": rest[0]})

        if verb == "add" and rest:
            results = [self._handle_catalog({"op": "add", "target": t}) for t in rest]
            return mcp_text({"added": len(results), "results": results})

        if verb == "connect" and rest:
            return self._handle_catalog({"op": "connect", "target": rest[0]})

        if verb == "buffer" and len(rest) >= 3:
            inp, dist_str = rest[0], rest[1].rstrip("mM")
            out_target = rest[-1]
            return self._handle_headless(
                {
                    "op": "buffer",
                    "input_path": inp,
                    "output_path": out_target,
                    "params": {"distance": float(dist_str)},
                }
            )

        if verb == "notebook" and rest:
            sub = rest[0].lower()
            if sub in ("list", "ls"):
                return self._handle_notebook({"op": "list"})
            if sub in ("new", "create") and len(rest) >= 2:
                return self._handle_notebook({"op": "create", "path": rest[1]})
            if sub == "open" and len(rest) >= 2:
                return self._handle_notebook({"op": "open_in_pro", "path": rest[1]})
            if sub == "run" and len(rest) >= 2:
                return self._handle_notebook({"op": "run_all", "path": rest[1]})

        raise ValueError(
            f"Unknown slash command '/{verb}'. Supported: /status, /catalog [q], /inspect <@item>, /add <@item...>, /connect <@path>, /buffer <@in> <dist_m> <@out>, /notebook <list|new|open|run> [@nb]."
        )
