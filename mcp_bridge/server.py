#!/usr/bin/env python3
"""
Token-Efficient MCP (Model Context Protocol) v3.0 stdio server for ArcGIS Pro.

Features:
  - Compact Mode (default, ARCGIS_MCP_PROFILE=compact): exposes 6 ultra-compact tools
    (~90% fewer prompt tokens!) while routing to all 42 live ArcGIS Pro SDK/CIM/GP tools.
    Set ARCGIS_MCP_PROFILE=full to expose all 42 flat tools directly.
  - Headless Dual-Engine GIS: runs ArcPy when licensed/available, or automatically
    falls back to Open-Source Python GIS (GeoPandas, Shapely, PyProj, NumPy, Rasterio)
    without freezing or opening the ArcGIS Pro UI.
  - Antigravity-style '@' Mentions & '/' Slash Commands: browse and add datasets,
    databases (.gdb, .sde, .gpkg), folders, and layers via @mentions and /commands.
  - ArcGIS Notebook (.ipynb) & Python Script (.py/.pyt) Studio: create, read, edit
    cells, execute code, save cell outputs, and open directly in ArcGIS Pro UI.
"""

from __future__ import annotations

import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Any, Dict, List, Optional

THIS_DIR = Path(__file__).resolve().parent
if str(THIS_DIR) not in sys.path:
    sys.path.insert(0, str(THIS_DIR))

from at_resolver import CatalogResolver  # noqa: E402
from compact_router import COMPACT_TOOLS, SLASH_PROMPTS, CompactMcpRouter, compact_json  # noqa: E402
from tool_catalog import (  # noqa: E402
    FALLBACK_PROMPTS,
    FALLBACK_RESOURCES,
    FALLBACK_TOOLS,
    OFFLINE_GUIDE_MARKDOWN,
)

DEFAULT_BRIDGE_URL = os.environ.get("ARCGIS_MCP_URL", "http://127.0.0.1:50550").rstrip("/")
REQUEST_TIMEOUT_SEC = float(os.environ.get("ARCGIS_MCP_TIMEOUT", "300"))
BRIDGE_TOKEN = os.environ.get("ARCGIS_MCP_TOKEN", "")

RESOURCE_TEMPLATES: List[Dict[str, Any]] = [
    {
        "uriTemplate": "arcgis://catalog/{query}",
        "name": "Search Catalog Pane & Workspace (@catalog)",
        "mimeType": "application/json",
        "description": "Fuzzy-search datasets, .gdb/.sde/.gpkg databases, folders, and scripts.",
    },
    {
        "uriTemplate": "arcgis://notebook/{name}",
        "name": "Read ArcGIS Notebook or Script (@notebook)",
        "mimeType": "application/json",
        "description": "Inspect cells of an ArcGIS Notebook (.ipynb) or Python script (.py).",
    },
]


def log(msg: str) -> None:
    sys.stderr.write(f"[arcgis-pro-mcp] {msg}\n")
    sys.stderr.flush()


def make_http_json(bridge_url: str, token: str):
    def _http_json(path_or_url: str, payload: Optional[Dict[str, Any]] = None, timeout: Optional[float] = None) -> Dict[str, Any]:
        url = path_or_url if path_or_url.startswith("http") else f"{bridge_url}{path_or_url}"
        data = json.dumps(payload).encode("utf-8") if payload is not None else None
        headers: Dict[str, str] = {}
        if data is not None:
            headers["Content-Type"] = "application/json"
        if token:
            headers["X-MCP-Token"] = token

        req = urllib.request.Request(
            url,
            data=data,
            headers=headers,
            method="POST" if data is not None else "GET",
        )
        with urllib.request.urlopen(req, timeout=timeout or REQUEST_TIMEOUT_SEC) as resp:
            return json.loads(resp.read().decode("utf-8"))

    return _http_json


class McpStdioServer:
    def __init__(self, bridge_url: str, profile: str = "compact", token: str = ""):
        self.bridge_url = bridge_url
        self.profile = profile.lower()
        self._http = make_http_json(bridge_url, token)
        self.resolver = CatalogResolver()
        self.router = CompactMcpRouter(self.resolver, self.call_bridge_tool)

    def call_bridge_tool(self, name: str, arguments: Dict[str, Any]) -> Dict[str, Any]:
        try:
            return self._http("/call", {"name": name, "arguments": arguments})
        except urllib.error.HTTPError as exc:
            body = exc.read().decode("utf-8", errors="replace")
            return {
                "content": [{"type": "text", "text": f"ArcGIS Pro bridge HTTP {exc.code}: {body}"}],
                "isError": True,
            }
        except Exception as exc:
            return {
                "content": [
                    {
                        "type": "text",
                        "text": (
                            f"ArcGIS Pro UI bridge offline at {self.bridge_url} ({exc}). "
                            "Tip: Use 'arcgis_headless', 'arcgis_notebook', or 'arcgis_catalog' to work headlessly without opening ArcGIS Pro!"
                        ),
                    }
                ],
                "isError": True,
            }

    def list_tools(self) -> List[Dict[str, Any]]:
        if self.profile == "full":
            try:
                data = self._http("/tools", timeout=2.0)
                tools = data.get("tools")
                if isinstance(tools, list) and tools:
                    return tools
            except Exception:
                pass
            return FALLBACK_TOOLS
        return COMPACT_TOOLS

    def list_resources(self) -> List[Dict[str, Any]]:
        resources = list(FALLBACK_RESOURCES)
        # Dynamically attach discovered local notebooks, databases, & datasets for '@' autocomplete!
        for item in self.resolver.scan_local_items(limit=25):
            mention = item["mention"]
            uri = f"arcgis://item/{urllib.parse.quote(mention, safe='')}"
            resources.append(
                {
                    "uri": uri,
                    "name": f"{mention} ({item['kind']})",
                    "mimeType": "application/json",
                    "description": item["path"],
                }
            )
        return resources

    def read_resource(self, uri: str) -> Dict[str, Any]:
        if uri.startswith("arcgis://catalog/"):
            q = urllib.parse.unquote(uri[len("arcgis://catalog/") :])
            data = self.resolver.search_catalog(query=q, bridge_caller=self.call_bridge_tool)
            return {"contents": [{"uri": uri, "mimeType": "application/json", "text": compact_json(data)}]}

        if uri.startswith("arcgis://notebook/"):
            nb_name = urllib.parse.unquote(uri[len("arcgis://notebook/") :])
            res = self.router.execute_tool("arcgis_notebook", {"op": "read", "path": f"@notebook/{nb_name}"})
            txt = (res.get("content") or [{}])[0].get("text", "{}")
            return {"contents": [{"uri": uri, "mimeType": "application/json", "text": txt}]}

        if uri.startswith("arcgis://item/"):
            mention = urllib.parse.unquote(uri[len("arcgis://item/") :])
            resolved = self.resolver.resolve_token(mention, self.call_bridge_tool)
            return {
                "contents": [
                    {
                        "uri": uri,
                        "mimeType": "application/json",
                        "text": compact_json({"mention": mention, "resolvedPath": resolved}),
                    }
                ]
            }

        try:
            return self._http("/resources/read", {"uri": uri}, timeout=5.0)
        except Exception as exc:
            if uri == "arcgis://guide/capabilities":
                return {"contents": [{"uri": uri, "mimeType": "text/markdown", "text": OFFLINE_GUIDE_MARKDOWN}]}
            return {
                "contents": [
                    {
                        "uri": uri,
                        "mimeType": "application/json",
                        "text": compact_json({"error": f"ArcGIS Pro bridge offline ({exc})"}),
                    }
                ]
            }

    def list_prompts(self) -> List[Dict[str, Any]]:
        return SLASH_PROMPTS + FALLBACK_PROMPTS

    def get_prompt(self, name: str, arguments: Dict[str, Any]) -> Dict[str, Any]:
        clean = name.lstrip("/").lower()
        if clean == "add":
            target = arguments.get("target", "@catalog")
            text = f"Resolve `{target}` using `arcgis_catalog(op='add', target='{target}')` and add it to the active ArcGIS Pro Map."
        elif clean == "catalog":
            q = arguments.get("query", "")
            text = f"Search Catalog Pane connections, databases, and workspace files via `arcgis_catalog(op='search', target='{q}')` and present the `@mention` handles concisely."
        elif clean == "headless":
            task = arguments.get("task", "")
            inputs = arguments.get("inputs", "")
            text = f"Execute GIS task headlessly via `arcgis_headless`: {task}. Inputs: {inputs}. Prefer open-source fallback automatically if ArcGIS Pro UI or optional extension license is unavailable."
        elif clean == "notebook":
            nb = arguments.get("notebook", "@notebook/analysis.ipynb")
            goal = arguments.get("goal", "")
            text = f"Use `arcgis_notebook` on `{nb}` to write clean markdown & Python/ArcPy/GeoPandas cells for: {goal}. Execute the cells (`run_all` or `run_cell`) so outputs are saved inside the `.ipynb`."
        elif clean == "layout":
            title = arguments.get("title", "PETA TEMATIK")
            paper = arguments.get("paper_size", "A4")
            pdf = arguments.get("output_pdf", "")
            text = f"Build publication layout `{title}` ({paper}) in 1 call via `arcgis_layout(op='quick_layout', title='{title}', paper_size='{paper}', output_path='{pdf}')`, then verify visually with `arcgis_layout(op='preview')`."
        else:
            try:
                return self._http("/prompts/get", {"name": name, "arguments": arguments}, timeout=5.0)
            except Exception:
                text = f"Execute ArcGIS Pro workflow '{name}' with arguments {compact_json(arguments)}."

        return {
            "description": f"/{clean}",
            "messages": [{"role": "user", "content": {"type": "text", "text": text}}],
        }

    def handle_message(self, msg: Dict[str, Any]) -> Optional[Dict[str, Any]]:
        msg_id = msg.get("id")
        method = msg.get("method", "")
        params = msg.get("params") or {}

        if msg_id is None:
            return None

        if method == "initialize":
            client_version = params.get("protocolVersion") or "2024-11-05"
            return {
                "jsonrpc": "2.0",
                "id": msg_id,
                "result": {
                    "protocolVersion": client_version,
                    "capabilities": {
                        "tools": {"listChanged": False},
                        "resources": {"listChanged": False},
                        "prompts": {"listChanged": False},
                    },
                    "serverInfo": {"name": "arcgis-pro-mcp", "version": "3.0.0"},
                },
            }

        if method == "ping":
            return {"jsonrpc": "2.0", "id": msg_id, "result": {}}

        if method == "tools/list":
            return {"jsonrpc": "2.0", "id": msg_id, "result": {"tools": self.list_tools()}}

        if method == "tools/call":
            tname = params.get("name", "")
            targs = params.get("arguments") or {}
            return {"jsonrpc": "2.0", "id": msg_id, "result": self.router.execute_tool(tname, targs)}

        if method == "resources/list":
            return {"jsonrpc": "2.0", "id": msg_id, "result": {"resources": self.list_resources()}}

        if method == "resources/templates/list":
            return {"jsonrpc": "2.0", "id": msg_id, "result": {"resourceTemplates": RESOURCE_TEMPLATES}}

        if method == "resources/read":
            return {"jsonrpc": "2.0", "id": msg_id, "result": self.read_resource(params.get("uri", ""))}

        if method == "prompts/list":
            return {"jsonrpc": "2.0", "id": msg_id, "result": {"prompts": self.list_prompts()}}

        if method == "prompts/get":
            return {
                "jsonrpc": "2.0",
                "id": msg_id,
                "result": self.get_prompt(params.get("name", ""), params.get("arguments") or {}),
            }

        return {
            "jsonrpc": "2.0",
            "id": msg_id,
            "error": {"code": -32601, "message": f"Method not found: {method}"},
        }


def main() -> int:
    bridge_url = os.environ.get("ARCGIS_MCP_URL", DEFAULT_BRIDGE_URL).rstrip("/")
    profile = os.environ.get("ARCGIS_MCP_PROFILE", "compact")
    token = os.environ.get("ARCGIS_MCP_TOKEN", BRIDGE_TOKEN)

    server = McpStdioServer(bridge_url=bridge_url, profile=profile, token=token)
    log(f"Starting stdio MCP server v3.0 (profile={profile}, bridge={bridge_url})")

    for raw_line in sys.stdin:
        line = raw_line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except json.JSONDecodeError as exc:
            log(f"Invalid JSON input: {exc}")
            continue

        response = server.handle_message(msg)
        if response is not None:
            sys.stdout.write(compact_json(response) + "\n")
            sys.stdout.flush()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
