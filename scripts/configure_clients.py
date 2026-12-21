#!/usr/bin/env python3
"""
Auto-configure VS Code, Claude Desktop, Claude Code, and Antigravity
to connect to the ArcGIS Pro MCP Bridge v3.0.

Automatically selects the compiled native Rust binary (`arcgis-pro-mcp.exe`)
if built, or falls back seamlessly to the zero-dependency Python stdio server.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import sys
from pathlib import Path
from typing import Any, Dict, List

REPO_ROOT = Path(__file__).resolve().parent.parent
PYTHON_SERVER = REPO_ROOT / "mcp_bridge" / "server.py"
RUST_BINARY = REPO_ROOT / "mcp_bridge_rs" / "target" / "release" / ("arcgis-pro-mcp.exe" if os.name == "nt" else "arcgis-pro-mcp")


def get_client_paths() -> Dict[str, Path]:
    appdata = Path(os.environ.get("APPDATA", Path.home() / "AppData" / "Roaming"))
    home = Path.home()
    return {
        "vscode": appdata / "Code" / "User" / "mcp.json",
        "vscode-workspace": REPO_ROOT / ".vscode" / "mcp.json",
        "claude": appdata / "Claude" / "claude_desktop_config.json",
        "claude-code": home / ".claude.json",
        "antigravity": home / ".gemini" / "antigravity" / "mcp_config.json",
    }


def resolve_command_and_args(runtime: str, python_exe: str) -> tuple[str, List[str], str]:
    rt = runtime.lower()
    if rt == "rust" or (rt == "auto" and RUST_BINARY.is_file()):
        if not RUST_BINARY.is_file():
            raise FileNotFoundError(
                f"Rust binary not built yet at {RUST_BINARY}. Run .\\scripts\\build_rust_bridge.ps1 or use --runtime auto."
            )
        return str(RUST_BINARY), [], "rust"
    return python_exe, [str(PYTHON_SERVER)], "python"


def build_entry(
    client: str,
    python_exe: str,
    port: int,
    runtime: str = "auto",
    profile: str = "compact",
    data_dirs: str = "",
) -> Dict[str, Any]:
    cmd, cmd_args, chosen_rt = resolve_command_and_args(runtime, python_exe)
    env_map: Dict[str, str] = {
        "ARCGIS_MCP_URL": f"http://127.0.0.1:{port}",
        "ARCGIS_MCP_PROFILE": profile,
    }
    if chosen_rt == "rust":
        env_map["ARCGIS_MCP_PYTHON"] = python_exe
    if data_dirs:
        env_map["ARCGIS_DATA_DIRS"] = data_dirs

    base = {
        "command": cmd,
        "args": cmd_args,
        "env": env_map,
    }
    if client.startswith("vscode"):
        return {"type": "stdio", **base}
    return base


def merge_config(
    path: Path,
    client: str,
    python_exe: str,
    port: int,
    dry_run: bool,
    runtime: str = "auto",
    profile: str = "compact",
    data_dirs: str = "",
) -> None:
    root_key = "servers" if client.startswith("vscode") else "mcpServers"
    data: Dict[str, Any] = {}

    if path.exists():
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
            if not isinstance(data, dict):
                data = {}
        except json.JSONDecodeError:
            print(f"[WARN] Existing file {path} is not valid JSON; skipping to avoid data loss.")
            return

    section = data.setdefault(root_key, {})
    if not isinstance(section, dict):
        print(f"[WARN] '{root_key}' in {path} is not an object; skipping.")
        return

    section["arcgis_pro"] = build_entry(client, python_exe, port, runtime=runtime, profile=profile, data_dirs=data_dirs)
    rendered = json.dumps(data, indent=2) + "\n"

    if dry_run:
        print(f"[DRY-RUN] {client} -> {path}\n{rendered}")
        return

    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists():
        backup = path.with_suffix(path.suffix + ".bak")
        shutil.copy2(path, backup)
    path.write_text(rendered, encoding="utf-8")
    print(f"[OK] Updated {client}: {path}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Configure MCP clients for ArcGIS Pro MCP Bridge v3.0.")
    parser.add_argument(
        "--clients",
        nargs="+",
        choices=["vscode", "vscode-workspace", "claude", "claude-code", "antigravity", "all"],
        default=["vscode", "claude", "antigravity"],
        help="Clients to configure (default: vscode claude antigravity).",
    )
    parser.add_argument("--port", type=int, default=50550, help="ArcGIS Pro HTTP bridge port (default: 50550).")
    parser.add_argument("--python", default=sys.executable, help="Python executable path for headless GIS worker.")
    parser.add_argument(
        "--runtime",
        choices=["auto", "rust", "python"],
        default="auto",
        help="MCP stdio binary runtime: 'auto' uses native Rust .exe if built, else Python (default: auto).",
    )
    parser.add_argument(
        "--profile",
        choices=["compact", "full"],
        default="compact",
        help="Tool schema profile: 'compact' (6 tools, ~90%% token savings) or 'full' (42 flat tools).",
    )
    parser.add_argument("--data-dirs", default="", help="Optional ';'-separated extra GIS catalog folders for @mentions.")
    parser.add_argument("--dry-run", action="store_true", help="Print changes without writing files.")
    args = parser.parse_args()

    paths = get_client_paths()
    targets = list(paths.keys()) if "all" in args.clients else args.clients

    for client in targets:
        merge_config(
            paths[client],
            client,
            args.python,
            args.port,
            args.dry_run,
            runtime=args.runtime,
            profile=args.profile,
            data_dirs=args.data_dirs,
        )

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
