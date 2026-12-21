"""
Antigravity-style '@' Mention & Catalog Pane Resolver for ArcGIS Pro MCP v3.0.

Indexes and fuzzy-resolves:
  - @layer/<LayerName>          -> active ArcGIS Pro map layer (or backing dataset path)
  - @gdb/<GdbName>/<Dataset>    -> File Geodatabase (.gdb) or Enterprise SDE (.sde) dataset
  - @db/<File.gpkg>/<Table>     -> GeoPackage (.gpkg) / SQLite spatial table (inspected in <1ms via sqlite3)
  - @folder/<Alias>/<RelPath>   -> ArcGIS Pro Catalog Folder Connection item
  - @notebook/<Name.ipynb>      -> ArcGIS Notebook (.ipynb)
  - @script/<Name.py>           -> Python script (.py / .pyt)
  - @<fuzzy_filename_or_stem>   -> Any GIS dataset, database, folder, or script in Catalog or Workspace
"""

from __future__ import annotations

import json
import os
import sqlite3
import time
from pathlib import Path
from typing import Any, Callable, Dict, List, Optional

GIS_EXTS = {
    ".shp",
    ".gpkg",
    ".geojson",
    ".json",
    ".kml",
    ".kmz",
    ".tif",
    ".tiff",
    ".asc",
    ".img",
    ".las",
    ".laz",
    ".csv",
    ".dbf",
    ".lyrx",
    ".sde",
    ".sqlite",
    ".aprx",
    ".ipynb",
    ".py",
    ".pyt",
    ".tbx",
    ".atbx",
}

SKIP_DIRS = {".git", "__pycache__", "node_modules", "bin", "obj", "target", ".venv", "venv", "dist"}


def list_gpkg_layers(gpkg_path: Path) -> List[Dict[str, str]]:
    """Fast <1ms SQLite inspection of GeoPackage layers without importing GeoPandas/GDAL."""
    layers: List[Dict[str, str]] = []
    if not gpkg_path.is_file():
        return layers
    try:
        uri = f"file:{gpkg_path.as_posix()}?mode=ro"
        with sqlite3.connect(uri, uri=True, timeout=1.0) as conn:
            cur = conn.execute("SELECT table_name, data_type FROM gpkg_contents ORDER BY table_name LIMIT 200")
            for tbl, dtype in cur.fetchall():
                layers.append({"name": str(tbl), "dataType": str(dtype)})
    except Exception:
        pass
    return layers


class CatalogResolver:
    def __init__(self, workspace_roots: Optional[List[Path]] = None):
        roots: List[Path] = []
        if workspace_roots:
            roots.extend(workspace_roots)
        env_dirs = os.environ.get("ARCGIS_DATA_DIRS", "")
        for part in env_dirs.split(os.pathsep):
            if part.strip():
                roots.append(Path(part.strip()))

        cwd = Path.cwd()
        roots.append(cwd)
        default_pro_projects = Path.home() / "Documents" / "ArcGIS" / "Projects"
        if default_pro_projects.is_dir():
            roots.append(default_pro_projects)

        dedup: List[Path] = []
        seen = set()
        for r in roots:
            try:
                rp = r.resolve()
            except Exception:
                rp = r
            key = str(rp).lower()
            if key not in seen and rp.exists():
                seen.add(key)
                dedup.append(rp)
        self.roots = dedup
        self._bridge_cache: Optional[Dict[str, Any]] = None
        self._bridge_cache_ts: float = 0.0

    def _fetch_bridge_catalog(
        self,
        bridge_caller: Optional[Callable[[str, Dict[str, Any]], Dict[str, Any]]],
        force: bool = False,
    ) -> Optional[Dict[str, Any]]:
        if bridge_caller is None:
            return None
        now = time.monotonic()
        if not force and self._bridge_cache is not None and (now - self._bridge_cache_ts) < 15.0:
            return self._bridge_cache
        try:
            res = bridge_caller("arcgis_catalog_items", {"limit": 150})
            if not res.get("isError"):
                txt = (res.get("content") or [{}])[0].get("text", "{}")
                data = json.loads(txt)
                if isinstance(data, dict):
                    self._bridge_cache = data
                    self._bridge_cache_ts = now
                    return data
        except Exception:
            pass
        return None

    def scan_local_items(self, query: str = "", limit: int = 80, max_depth: int = 4) -> List[Dict[str, Any]]:
        q = query.strip().lstrip("@/").lower()
        items: List[Dict[str, Any]] = []
        seen = set()

        def walk(curr: Path, root: Path, depth: int) -> None:
            if len(items) >= limit or depth > max_depth:
                return
            try:
                entries = sorted(curr.iterdir(), key=lambda e: (not e.is_dir(), e.name.lower()))
            except OSError:
                return

            for entry in entries:
                if len(items) >= limit:
                    return
                name_lower = entry.name.lower()
                if name_lower in SKIP_DIRS:
                    continue

                ext = entry.suffix.lower()
                norm = str(entry.resolve())

                # File Geodatabase directory (.gdb)
                if entry.is_dir() and ext == ".gdb":
                    if not q or q in name_lower or q in norm.lower() or q == "gdb":
                        if norm.lower() not in seen:
                            seen.add(norm.lower())
                            items.append(
                                {
                                    "mention": f"@gdb/{entry.name}",
                                    "kind": "geodatabase",
                                    "name": entry.name,
                                    "path": norm,
                                }
                            )
                    continue

                if entry.is_dir():
                    walk(entry, root, depth + 1)
                    continue

                if ext not in GIS_EXTS:
                    continue

                rel = entry.relative_to(root).as_posix()
                if ext == ".ipynb":
                    kind, mention = "notebook", f"@notebook/{entry.name}"
                elif ext in (".py", ".pyt"):
                    kind, mention = "script", f"@script/{entry.name}"
                elif ext in (".gpkg", ".sqlite", ".sde"):
                    kind, mention = "database", f"@db/{entry.name}"
                else:
                    kind, mention = "dataset", f"@catalog/{rel}"

                if not q or q in name_lower or q in rel.lower() or q in kind or q in mention.lower():
                    if norm.lower() not in seen:
                        seen.add(norm.lower())
                        rec: Dict[str, Any] = {
                            "mention": mention,
                            "kind": kind,
                            "name": entry.name,
                            "path": norm,
                        }
                        if ext == ".gpkg":
                            gpkg_lyrs = list_gpkg_layers(entry)
                            if gpkg_lyrs:
                                rec["layers"] = [
                                    {"name": l["name"], "mention": f"@db/{entry.name}/{l['name']}"}
                                    for l in gpkg_lyrs[:30]
                                ]
                        items.append(rec)
                elif ext == ".gpkg":
                    # Also check if query matches a table inside the GeoPackage!
                    for l in list_gpkg_layers(entry):
                        if q in l["name"].lower():
                            sub_path = f"{norm}|layer={l['name']}"
                            if sub_path.lower() not in seen:
                                seen.add(sub_path.lower())
                                items.append(
                                    {
                                        "mention": f"@db/{entry.name}/{l['name']}",
                                        "kind": "gpkg_layer",
                                        "name": l["name"],
                                        "path": sub_path,
                                    }
                                )

        for root in self.roots:
            walk(root, root, 0)
            if len(items) >= limit:
                break
        return items

    def search_catalog(
        self,
        query: str = "",
        limit: int = 60,
        bridge_caller: Optional[Callable[[str, Dict[str, Any]], Dict[str, Any]]] = None,
    ) -> Dict[str, Any]:
        bridge_data = self._fetch_bridge_catalog(bridge_caller, force=bool(query))
        local_items = self.scan_local_items(query=query, limit=limit)
        out: Dict[str, Any] = {"query": query or "*", "localCount": len(local_items), "items": local_items}
        if bridge_data:
            out["proProject"] = bridge_data.get("project")
            out["defaultGdb"] = bridge_data.get("defaultGdb")
            out["proLayers"] = bridge_data.get("layers", [])[:limit]
            out["proDatabases"] = bridge_data.get("databases", [])[:limit]
            out["proNotebooks"] = bridge_data.get("notebooksAndScripts", [])[:limit]
        return out

    def resolve_token(
        self,
        value: str,
        bridge_caller: Optional[Callable[[str, Dict[str, Any]], Dict[str, Any]]] = None,
        prefer_layer_name: bool = False,
    ) -> str:
        """
        Resolves an '@...' token to a concrete filesystem/GDB/GPKG path (or layer name).
        Leaves normal strings untouched.
        """
        if not isinstance(value, str):
            return value
        stripped = value.strip()
        if not stripped.startswith("@"):
            return value

        token = stripped[1:]
        if not token:
            return value

        # If user wrote @C:\path\file.shp directly, strip '@'
        if os.path.exists(token):
            return str(Path(token).resolve())

        parts = token.replace("\\", "/").split("/")
        prefix = parts[0].lower()
        rest = "/".join(parts[1:]) if len(parts) > 1 else ""

        bridge_data = self._fetch_bridge_catalog(bridge_caller)

        # 1. @layer/<LayerName>
        if prefix == "layer" and rest:
            if prefer_layer_name:
                return rest
            if bridge_data:
                for lyr in bridge_data.get("layers", []):
                    if lyr.get("name", "").lower() == rest.lower():
                        return lyr.get("path") or rest
            return rest

        # 2. @gdb/<Dataset> or @gdb/<GdbName>/<Dataset>
        if prefix in ("gdb", "sde") and rest:
            if bridge_data:
                dbs = bridge_data.get("databases", [])
                for db in dbs:
                    db_name = db.get("name", "")
                    db_path = db.get("path", "")
                    if rest.lower().startswith(db_name.lower() + "/"):
                        ds_sub = rest[len(db_name) + 1 :]
                        return os.path.join(db_path, ds_sub.replace("/", os.sep))
                # Otherwise attach to defaultGdb if present
                def_gdb = bridge_data.get("defaultGdb")
                if def_gdb:
                    return os.path.join(def_gdb, rest.replace("/", os.sep))
            # Check local .gdb directories
            local_gdbs = [i for i in self.scan_local_items("gdb", limit=50) if i["kind"] == "geodatabase"]
            for g in local_gdbs:
                gname = g["name"]
                if rest.lower().startswith(gname.lower() + "/"):
                    ds_sub = rest[len(gname) + 1 :]
                    return os.path.join(g["path"], ds_sub.replace("/", os.sep))
            if local_gdbs:
                return os.path.join(local_gdbs[0]["path"], rest.replace("/", os.sep))

        # 3. @db/<file.gpkg>/<layer> or @<file.gpkg>/<layer>
        gpkg_candidate = rest if prefix == "db" else token
        if ".gpkg/" in gpkg_candidate.lower():
            idx = gpkg_candidate.lower().find(".gpkg/")
            gpkg_part = gpkg_candidate[: idx + 5]
            lyr_part = gpkg_candidate[idx + 6 :]
            resolved_gpkg = self.resolve_token("@" + gpkg_part, bridge_caller)
            return f"{resolved_gpkg}|layer={lyr_part}"

        # 4. @folder/<alias>/<relpath> in Pro Catalog
        if prefix == "folder" and rest and bridge_data:
            f_parts = rest.split("/", 1)
            f_alias = f_parts[0].lower()
            f_rel = f_parts[1] if len(f_parts) > 1 else ""
            for fld in bridge_data.get("folders", []):
                if fld.get("alias", "").lower() == f_alias:
                    base_p = fld.get("path", "")
                    return os.path.join(base_p, f_rel.replace("/", os.sep)) if f_rel else base_p

        # 5. Relative to any workspace root (e.g. @data/roads.shp or @notebook/new.ipynb)
        search_target = rest if prefix in ("catalog", "notebook", "script", "db", "workspace", "file") and rest else token
        for root in self.roots:
            direct = root / search_target
            if direct.exists():
                return str(direct.resolve())

        # 6. Fuzzy filename / stem search across local items + Pro Catalog
        target_lower = Path(search_target).name.lower()
        candidates = self.scan_local_items(query=target_lower, limit=30)
        for c in candidates:
            if c["name"].lower() == target_lower:
                return c["path"]
        if candidates:
            return candidates[0]["path"]

        # If creating a brand-new notebook/script/output via @notebook/foo.ipynb or @out/res.gpkg, anchor in primary workspace root
        if prefix in ("notebook", "script", "out", "output") and rest and self.roots:
            return str((self.roots[0] / rest).resolve())

        return value

    def resolve_in_structure(
        self,
        obj: Any,
        bridge_caller: Optional[Callable[[str, Dict[str, Any]], Dict[str, Any]]] = None,
        parent_key: str = "",
    ) -> Any:
        prefer_layer = parent_key in ("layer_name", "zoom_layer", "reference_layer")
        if isinstance(obj, str):
            return self.resolve_token(obj, bridge_caller=bridge_caller, prefer_layer_name=prefer_layer)
        if isinstance(obj, list):
            return [self.resolve_in_structure(v, bridge_caller, parent_key) for v in obj]
        if isinstance(obj, dict):
            return {k: self.resolve_in_structure(v, bridge_caller, k) for k, v in obj.items()}
        return obj
