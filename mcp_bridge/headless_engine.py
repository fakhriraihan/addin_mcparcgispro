"""
Headless Dual-Engine GIS Processor for ArcGIS Pro MCP v3.0.

Routes geospatial analysis, 3D/terrain, geostatistics, and data management tasks:
  1. Via ArcPy (in-process bridge or headless propy.bat) when ArcGIS Pro & required
     extensions are available and licensed.
  2. Via legitimate Open-Source Python GIS (GeoPandas, Shapely, PyProj, NumPy, and
     optional Rasterio/SciPy) when running 100% headless without ArcGIS Pro UI or
     when an optional ArcGIS Pro extension is not available on the current license tier.

Note: Never modifies or bypasses any license check; uses standard open-source
spatial algorithms on the underlying datasets.
"""

from __future__ import annotations

import io
import json
import math
import os
import subprocess
import sys
import traceback
from pathlib import Path
from typing import Any, Callable, Dict, List, Optional, Tuple


# Map high-level operations to optional ArcGIS extension codes
REQUIRED_ARCGIS_EXT: Dict[str, Optional[str]] = {
    "idw": "Spatial",
    "kriging": "GeoStats",
    "terrain": "3D",
    "viewshed": "3D",
}


def find_propy_bat() -> Optional[str]:
    candidates = [
        os.environ.get("ARCGIS_PROPY_PATH", ""),
        r"C:\Program Files\ArcGIS\Pro\bin\Python\scripts\propy.bat",
        r"D:\Program Files\ArcGIS\Pro\bin\Python\scripts\propy.bat",
    ]
    for c in candidates:
        if c and os.path.isfile(c):
            return c
    return None


def detect_opensource_capabilities() -> Dict[str, bool]:
    caps: Dict[str, bool] = {}
    for pkg in ("geopandas", "shapely", "pyproj", "numpy", "rasterio", "scipy"):
        try:
            __import__(pkg)
            caps[pkg] = True
        except ImportError:
            caps[pkg] = False
    return caps


def _split_dataset_and_layer(path_spec: str) -> Tuple[str, Optional[str]]:
    """
    Supports:
      - 'C:/data/admin.gpkg|layer=kecamatan'
      - 'C:/data/Default.gdb/Jalan'  (splits .gdb folder & feature class layer!)
      - 'C:/data/roads.shp'
    """
    if "|layer=" in path_spec:
        base, lyr = path_spec.split("|layer=", 1)
        return base, lyr

    norm = path_spec.replace("/", os.sep)
    lower = norm.lower()
    gdb_idx = lower.find(".gdb" + os.sep)
    if gdb_idx != -1:
        gdb_dir = norm[: gdb_idx + 4]
        sub = norm[gdb_idx + 5 :].strip(os.sep)
        # Handle FeatureDataset\FeatureClass -> FeatureClass
        fc_name = os.path.basename(sub)
        return gdb_dir, fc_name or None

    gpkg_idx = lower.find(".gpkg" + os.sep)
    if gpkg_idx != -1:
        gpkg_file = norm[: gpkg_idx + 5]
        lyr_name = norm[gpkg_idx + 6 :].strip(os.sep)
        return gpkg_file, lyr_name or None

    return path_spec, None


def _read_gdf(path_spec: str, x_field: str = "lon", y_field: str = "lat", crs: str = "EPSG:4326"):
    import geopandas as gpd
    import pandas as pd

    ds_path, layer = _split_dataset_and_layer(path_spec)
    ext = Path(ds_path).suffix.lower()

    if ext == ".csv":
        df = pd.read_csv(ds_path)
        if x_field not in df.columns or y_field not in df.columns:
            # Auto-detect common lon/lat column names
            cols_lower = {c.lower(): c for c in df.columns}
            x_col = cols_lower.get(x_field.lower()) or cols_lower.get("longitude") or cols_lower.get("x") or cols_lower.get("lon")
            y_col = cols_lower.get(y_field.lower()) or cols_lower.get("latitude") or cols_lower.get("y") or cols_lower.get("lat")
            if not x_col or not y_col:
                raise ValueError(f"CSV '{ds_path}' requires x_field/y_field columns (found {list(df.columns)}).")
        else:
            x_col, y_col = x_field, y_field
        return gpd.GeoDataFrame(df, geometry=gpd.points_from_xy(df[x_col], df[y_col]), crs=crs)

    if layer:
        return gpd.read_file(ds_path, layer=layer)
    return gpd.read_file(ds_path)


def _write_gdf(gdf, output_path: str) -> str:
    ds_path, layer = _split_dataset_and_layer(output_path)
    Path(ds_path).parent.mkdir(parents=True, exist_ok=True)
    ext = Path(ds_path).suffix.lower()

    if ext == ".gpkg":
        gdf.to_file(ds_path, layer=layer or Path(ds_path).stem, driver="GPKG")
        return f"{ds_path}|layer={layer}" if layer else ds_path
    if ext in (".geojson", ".json"):
        gdf.to_file(ds_path, driver="GeoJSON")
        return ds_path
    if ext == ".csv":
        out_df = gdf.copy()
        out_df["wkt"] = gdf.geometry.to_wkt()
        out_df.drop(columns=["geometry"]).to_csv(ds_path, index=False)
        return ds_path
    # Default shapefile or auto-detected driver
    gdf.to_file(ds_path)
    return ds_path


def _metric_crs_for(gdf):
    if gdf.crs is not None and not gdf.crs.is_geographic:
        return gdf.crs
    try:
        return gdf.estimate_utm_crs()
    except Exception:
        return "EPSG:3857"


def _write_esri_ascii_grid(path: str, grid, xmin: float, ymin: float, cellsize: float, nodata: float = -9999.0) -> str:
    import numpy as np

    Path(path).parent.mkdir(parents=True, exist_ok=True)
    nrows, ncols = grid.shape
    arr = np.where(np.isnan(grid), nodata, grid)
    # Esri ASCII grid rows go from top (ymax) to bottom (ymin)
    arr_top_down = np.flipud(arr)
    header = (
        f"ncols         {ncols}\n"
        f"nrows         {nrows}\n"
        f"xllcorner     {xmin:.6f}\n"
        f"yllcorner     {ymin:.6f}\n"
        f"cellsize      {cellsize:.6f}\n"
        f"NODATA_value  {nodata}\n"
    )
    with open(path, "w", encoding="utf-8") as f:
        f.write(header)
        np.savetxt(f, arr_top_down, fmt="%.4f")
    return path


def _read_grid(path: str) -> Tuple[Any, float, float, float]:
    """Reads GeoTIFF (if rasterio installed) or Esri ASCII Grid (.asc)."""
    import numpy as np

    ext = Path(path).suffix.lower()
    if ext in (".tif", ".tiff"):
        import rasterio

        with rasterio.open(path) as src:
            arr = src.read(1).astype(float)
            if src.nodata is not None:
                arr[arr == src.nodata] = np.nan
            # Flip so row 0 = ymin (bottom-up) matching our math helper
            arr_bu = np.flipud(arr)
            cellsize = float(abs(src.transform.a))
            xmin = float(src.bounds.left)
            ymin = float(src.bounds.bottom)
            return arr_bu, xmin, ymin, cellsize

    # Parse Esri ASCII Grid (.asc)
    meta: Dict[str, float] = {}
    with open(path, "r", encoding="utf-8") as f:
        lines = []
        for _ in range(6):
            line = f.readline().strip()
            parts = line.split()
            if len(parts) >= 2:
                meta[parts[0].lower()] = float(parts[1])
        for line in f:
            if line.strip():
                lines.append([float(v) for v in line.split()])

    arr_td = np.array(lines, dtype=float)
    nodata = meta.get("nodata_value", -9999.0)
    arr_td[arr_td == nodata] = np.nan
    arr_bu = np.flipud(arr_td)
    return arr_bu, meta.get("xllcorner", 0.0), meta.get("yllcorner", 0.0), meta.get("cellsize", 1.0)


def _save_grid_output(grid, xmin: float, ymin: float, cellsize: float, crs_obj: Any, output_path: str, value_name: str = "value") -> str:
    """
    Writes raster to GeoTIFF (when rasterio is available & .tif requested),
    Esri ASCII Grid (.asc — natively readable by ArcGIS Pro!), or GeoPackage grid cells (.gpkg).
    """
    import numpy as np

    ext = Path(output_path).suffix.lower()
    Path(output_path).parent.mkdir(parents=True, exist_ok=True)

    if ext in (".tif", ".tiff"):
        try:
            import rasterio
            from rasterio.transform import from_origin

            nrows, ncols = grid.shape
            ymax = ymin + nrows * cellsize
            transform = from_origin(xmin, ymax, cellsize, cellsize)
            arr_td = np.flipud(np.where(np.isnan(grid), -9999.0, grid)).astype("float32")
            with rasterio.open(
                output_path,
                "w",
                driver="GTiff",
                height=nrows,
                width=ncols,
                count=1,
                dtype="float32",
                crs=str(crs_obj) if crs_obj else None,
                transform=transform,
                nodata=-9999.0,
            ) as dst:
                dst.write(arr_td, 1)
            return output_path
        except ImportError:
            # Gracefully write Esri .asc alongside if rasterio is not installed
            asc_path = str(Path(output_path).with_suffix(".asc"))
            _write_esri_ascii_grid(asc_path, grid, xmin, ymin, cellsize)
            if crs_obj:
                try:
                    from pyproj import CRS
                    Path(asc_path).with_suffix(".prj").write_text(CRS.from_user_input(crs_obj).to_wkt(), encoding="utf-8")
                except Exception:
                    pass
            return asc_path

    if ext in (".gpkg", ".shp", ".geojson"):
        import geopandas as gpd
        from shapely.geometry import box

        nrows, ncols = grid.shape
        polys = []
        vals = []
        for r in range(nrows):
            for c in range(ncols):
                v = float(grid[r, c])
                if math.isnan(v):
                    continue
                x0 = xmin + c * cellsize
                y0 = ymin + r * cellsize
                polys.append(box(x0, y0, x0 + cellsize, y0 + cellsize))
                vals.append(round(v, 5))
        gdf = gpd.GeoDataFrame({value_name: vals}, geometry=polys, crs=crs_obj)
        return _write_gdf(gdf, output_path)

    # Default Esri ASCII Grid (.asc) + .prj (directly supported by ArcGIS Pro LayerFactory!)
    asc_out = output_path if ext == ".asc" else str(Path(output_path).with_suffix(".asc"))
    _write_esri_ascii_grid(asc_out, grid, xmin, ymin, cellsize)
    if crs_obj:
        try:
            from pyproj import CRS
            Path(asc_out).with_suffix(".prj").write_text(CRS.from_user_input(crs_obj).to_wkt(), encoding="utf-8")
        except Exception:
            pass
    return asc_out


def run_opensource_operation(operation: str, params: Dict[str, Any]) -> Dict[str, Any]:
    """Executes vector, terrain/3D, geostatistical, or custom Python operations headlessly."""
    op = operation.lower().strip()

    if op == "custom_python":
        code = params.get("python_code") or params.get("code") or ""
        if not code:
            raise ValueError("Missing 'python_code' for custom_python operation.")
        stdout_buf = io.StringIO()
        old_out = sys.stdout
        sys.stdout = stdout_buf
        try:
            ns: Dict[str, Any] = {"__name__": "__main__", "params": params}
            for alias, mod_name in (("np", "numpy"), ("gpd", "geopandas"), ("shapely", "shapely"), ("pyproj", "pyproj")):
                try:
                    ns[alias] = __import__(mod_name)
                except ImportError:
                    pass
            exec(compile(code, "<headless_gis>", "exec"), ns, ns)
            res_val = ns.get("result")
            try:
                json.dumps(res_val)
            except TypeError:
                res_val = str(res_val)
            return {"engine": "opensource", "op": op, "result": res_val, "stdout": stdout_buf.getvalue().strip()}
        finally:
            sys.stdout = old_out

    if op == "inspect":
        inp = params["input_path"]
        ext = Path(_split_dataset_and_layer(inp)[0]).suffix.lower()
        if ext in (".asc", ".tif", ".tiff"):
            import numpy as np

            grid, xmin, ymin, cs = _read_grid(inp)
            return {
                "engine": "opensource",
                "type": "raster_grid",
                "path": inp,
                "shape": list(grid.shape),
                "cellsize": cs,
                "xmin": xmin,
                "ymin": ymin,
                "min": round(float(np.nanmin(grid)), 4),
                "max": round(float(np.nanmax(grid)), 4),
                "mean": round(float(np.nanmean(grid)), 4),
            }

        gdf = _read_gdf(inp)
        sample_cols = [c for c in gdf.columns if c != gdf.geometry.name]
        return {
            "engine": "opensource",
            "type": "vector",
            "path": inp,
            "count": len(gdf),
            "crs": str(gdf.crs) if gdf.crs else None,
            "geomTypes": list(gdf.geom_type.unique()),
            "bounds": [round(float(b), 6) for b in gdf.total_bounds] if len(gdf) else [],
            "fields": {c: str(gdf[c].dtype) for c in sample_cols},
            "sample": json.loads(gdf[sample_cols].head(3).to_json(orient="records")),
        }

    # Vector Spatial Analysis & Data Management
    if op in (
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
    ):
        import geopandas as gpd
        import numpy as np

        inp = params["input_path"]
        out_path = params.get("output_path")
        gdf = _read_gdf(
            inp,
            x_field=params.get("x_field", "lon"),
            y_field=params.get("y_field", "lat"),
            crs=params.get("input_crs", "EPSG:4326"),
        )

        if op == "buffer":
            dist = float(params.get("distance", 100.0))
            unit = (params.get("unit") or "meters").lower()
            orig_crs = gdf.crs
            if unit in ("m", "meter", "meters") and orig_crs is not None and orig_crs.is_geographic:
                metric_crs = _metric_crs_for(gdf)
                work = gdf.to_crs(metric_crs)
                work["geometry"] = work.geometry.buffer(dist)
                res_gdf = work.to_crs(orig_crs)
            else:
                res_gdf = gdf.copy()
                res_gdf["geometry"] = res_gdf.geometry.buffer(dist)
            if params.get("dissolve", False):
                res_gdf = res_gdf.dissolve().reset_index(drop=True)

        elif op in ("clip", "intersect", "union", "difference"):
            overlay_gdf = _read_gdf(params["overlay_path"])
            if gdf.crs and overlay_gdf.crs and gdf.crs != overlay_gdf.crs:
                overlay_gdf = overlay_gdf.to_crs(gdf.crs)
            if op == "clip":
                res_gdf = gpd.clip(gdf, overlay_gdf)
            else:
                how_map = {"intersect": "intersection", "union": "union", "difference": "difference"}
                res_gdf = gpd.overlay(gdf, overlay_gdf, how=how_map[op], keep_geom_type=False)

        elif op == "dissolve":
            by_fields = params.get("by")
            aggfunc = params.get("aggfunc", "first")
            res_gdf = gdf.dissolve(by=by_fields, aggfunc=aggfunc).reset_index()

        elif op == "spatial_join":
            right_gdf = _read_gdf(params["join_path"])
            if gdf.crs and right_gdf.crs and gdf.crs != right_gdf.crs:
                right_gdf = right_gdf.to_crs(gdf.crs)
            predicate = params.get("predicate", "intersects")
            how = params.get("how", "inner")
            res_gdf = gpd.sjoin(gdf, right_gdf, how=how, predicate=predicate)
            if "index_right" in res_gdf.columns:
                res_gdf = res_gdf.drop(columns=["index_right"])

        elif op == "nearest_join":
            right_gdf = _read_gdf(params["join_path"])
            orig_crs = gdf.crs
            metric_crs = _metric_crs_for(gdf)
            left_m = gdf.to_crs(metric_crs) if orig_crs else gdf
            right_m = right_gdf.to_crs(metric_crs) if right_gdf.crs else right_gdf
            joined = gpd.sjoin_nearest(left_m, right_m, how="left", distance_col="dist_m")
            if "index_right" in joined.columns:
                joined = joined.drop(columns=["index_right"])
            res_gdf = joined.to_crs(orig_crs) if orig_crs else joined

        elif op == "reproject":
            target_crs = params["target_crs"]
            res_gdf = gdf.to_crs(target_crs)

        elif op == "centroid":
            orig_crs = gdf.crs
            work = gdf.to_crs(_metric_crs_for(gdf)) if (orig_crs and orig_crs.is_geographic) else gdf.copy()
            work["geometry"] = work.geometry.centroid
            res_gdf = work.to_crs(orig_crs) if (orig_crs and orig_crs.is_geographic) else work

        elif op == "convex_hull":
            res_gdf = gdf.copy()
            if params.get("all_features", True):
                hull = gdf.union_all().convex_hull
                res_gdf = gpd.GeoDataFrame({"id": [1]}, geometry=[hull], crs=gdf.crs)
            else:
                res_gdf["geometry"] = res_gdf.geometry.convex_hull

        elif op == "voronoi":
            from shapely.ops import voronoi_diagram

            pts = gdf.union_all()
            diagram = voronoi_diagram(pts)
            polys = list(diagram.geoms) if hasattr(diagram, "geoms") else [diagram]
            res_gdf = gpd.GeoDataFrame({"zone_id": list(range(1, len(polys) + 1))}, geometry=polys, crs=gdf.crs)

        elif op == "simplify":
            tol = float(params.get("tolerance", 10.0))
            res_gdf = gdf.copy()
            res_gdf["geometry"] = res_gdf.geometry.simplify(tol, preserve_topology=True)

        elif op == "query_filter":
            expr = params.get("query")
            res_gdf = gdf.query(expr) if expr else gdf
            stats_col = params.get("stats_field")
            stats = None
            if stats_col and stats_col in res_gdf.columns:
                s = res_gdf[stats_col].dropna()
                stats = {
                    "count": int(s.count()),
                    "min": float(s.min()) if len(s) else None,
                    "max": float(s.max()) if len(s) else None,
                    "sum": float(s.sum()) if len(s) else None,
                    "mean": float(s.mean()) if len(s) else None,
                }
            if not out_path:
                cols = [c for c in res_gdf.columns if c != res_gdf.geometry.name]
                limit = int(params.get("limit", 25))
                return {
                    "engine": "opensource",
                    "op": op,
                    "matched": len(res_gdf),
                    "stats": stats,
                    "records": json.loads(res_gdf[cols].head(limit).to_json(orient="records")),
                }

        elif op == "calculate_field":
            field_name = params["field_name"]
            expression = params["expression"]
            res_gdf = gdf.copy()
            local_env = {"df": res_gdf, "gdf": res_gdf, "np": np, "geom": res_gdf.geometry}
            for col in res_gdf.columns:
                if col.isidentifier():
                    local_env[col] = res_gdf[col]
            res_gdf[field_name] = eval(expression, {"__builtins__": {"abs": abs, "round": round, "min": min, "max": max, "len": len}}, local_env)

        written = _write_gdf(res_gdf, out_path) if out_path else None
        return {
            "engine": "opensource",
            "op": op,
            "inputCount": len(gdf),
            "outputCount": len(res_gdf),
            "crs": str(res_gdf.crs) if res_gdf.crs else None,
            "outputPath": written,
        }

    # Geostatistics: IDW & Ordinary Kriging (pure NumPy + GeoPandas — zero optional extensions required!)
    if op in ("idw", "kriging"):
        import numpy as np

        gdf = _read_gdf(params["input_path"])
        val_field = params["value_field"]
        pts_gdf = gdf.dropna(subset=[val_field]).copy()
        pts_gdf["geometry"] = pts_gdf.geometry.centroid

        xs = np.array([g.x for g in pts_gdf.geometry], dtype=float)
        ys = np.array([g.y for g in pts_gdf.geometry], dtype=float)
        zs = pts_gdf[val_field].astype(float).to_numpy()

        if len(zs) < 3:
            raise ValueError(f"At least 3 valid sample points are required for {op} (found {len(zs)}).")

        xmin, ymin, xmax, ymax = [float(v) for v in pts_gdf.total_bounds]
        span = max(xmax - xmin, ymax - ymin) or 1.0
        pad = span * 0.05
        xmin -= pad
        ymin -= pad
        xmax += pad
        ymax += pad

        grid_res = int(params.get("grid_size", 50))
        cellsize = float(params.get("cellsize") or ((xmax - xmin) / max(grid_res, 10)))
        ncols = max(2, min(400, int(math.ceil((xmax - xmin) / cellsize))))
        nrows = max(2, min(400, int(math.ceil((ymax - ymin) / cellsize))))

        gx = xmin + (np.arange(ncols) + 0.5) * cellsize
        gy = ymin + (np.arange(nrows) + 0.5) * cellsize
        gxx, gyy = np.meshgrid(gx, gy)
        flat_x = gxx.ravel()[:, None]
        flat_y = gyy.ravel()[:, None]

        dists = np.hypot(flat_x - xs[None, :], flat_y - ys[None, :])

        if op == "idw":
            power = float(params.get("power", 2.0))
            weights = 1.0 / np.maximum(dists, 1e-9) ** power
            pred = (weights @ zs) / np.sum(weights, axis=1)
            grid = pred.reshape((nrows, ncols))
        else:
            # Ordinary Kriging with exponential semivariogram
            pair_d = np.hypot(xs[:, None] - xs[None, :], ys[:, None] - ys[None, :])
            sill = float(np.var(zs)) or 1.0
            nugget = sill * 0.05
            eff_range = float(np.percentile(pair_d[pair_d > 0], 60)) if np.any(pair_d > 0) else 1.0

            def gamma(h):
                return np.where(h == 0, 0.0, nugget + (sill - nugget) * (1.0 - np.exp(-3.0 * h / max(eff_range, 1e-9))))

            n = len(zs)
            K = np.ones((n + 1, n + 1), dtype=float)
            K[:n, :n] = gamma(pair_d)
            K[n, n] = 0.0
            # Small diagonal Tikhonov regularization for duplicate coordinates
            K[:n, :n] += np.eye(n) * (sill * 1e-6)

            rhs = np.ones((len(flat_x), n + 1), dtype=float)
            rhs[:, :n] = gamma(dists)
            # Solve K * W^T = rhs^T
            sol = np.linalg.solve(K, rhs.T)
            weights = sol[:n, :].T
            pred = weights @ zs
            grid = pred.reshape((nrows, ncols))

        out_path = params["output_path"]
        saved = _save_grid_output(grid, xmin, ymin, cellsize, pts_gdf.crs, out_path, value_name=val_field)
        return {
            "engine": "opensource",
            "op": op,
            "samplePoints": len(zs),
            "gridShape": [nrows, ncols],
            "cellsize": round(cellsize, 6),
            "minPredicted": round(float(np.nanmin(grid)), 4),
            "maxPredicted": round(float(np.nanmax(grid)), 4),
            "outputPath": saved,
        }

    # 3D Terrain & Viewshed Analysis (Slope, Aspect, Hillshade, Radial Viewshed)
    if op in ("terrain", "viewshed"):
        import numpy as np

        dem, xmin, ymin, cellsize = _read_grid(params["input_path"])
        out_path = params["output_path"]
        crs_str = params.get("crs")

        if op == "terrain":
            derivative = (params.get("derivative") or "slope").lower()
            dz_dy, dz_dx = np.gradient(dem, cellsize, cellsize)

            if derivative == "slope":
                out_grid = np.degrees(np.arctan(np.hypot(dz_dx, dz_dy)))
            elif derivative == "aspect":
                out_grid = (np.degrees(np.arctan2(-dz_dx, dz_dy)) + 360.0) % 360.0
            elif derivative == "hillshade":
                az_rad = math.radians(float(params.get("azimuth", 315.0)))
                alt_rad = math.radians(float(params.get("altitude", 45.0)))
                slope_rad = np.arctan(np.hypot(dz_dx, dz_dy))
                aspect_rad = np.arctan2(dz_dy, -dz_dx)
                hs = 255.0 * (
                    math.sin(alt_rad) * np.cos(slope_rad)
                    + math.cos(alt_rad) * np.sin(slope_rad) * np.cos(az_rad - aspect_rad)
                )
                out_grid = np.clip(hs, 0.0, 255.0)
            else:
                raise ValueError(f"Unsupported terrain derivative '{derivative}'. Use slope, aspect, or hillshade.")

            saved = _save_grid_output(out_grid, xmin, ymin, cellsize, crs_str, out_path, value_name=derivative)
            return {
                "engine": "opensource",
                "op": f"terrain.{derivative}",
                "gridShape": list(out_grid.shape),
                "min": round(float(np.nanmin(out_grid)), 3),
                "max": round(float(np.nanmax(out_grid)), 3),
                "outputPath": saved,
            }

        # 3D Viewshed (observer x, y, observer_height)
        nrows, ncols = dem.shape
        obs_x = float(params.get("observer_x", xmin + ncols * cellsize * 0.5))
        obs_y = float(params.get("observer_y", ymin + nrows * cellsize * 0.5))
        obs_h = float(params.get("observer_height", 2.0))
        max_dist = float(params.get("max_distance", max(nrows, ncols) * cellsize))

        c0 = int(np.clip((obs_x - xmin) / cellsize, 0, ncols - 1))
        r0 = int(np.clip((obs_y - ymin) / cellsize, 0, nrows - 1))
        z0 = float(dem[r0, c0]) + obs_h

        vis = np.zeros((nrows, ncols), dtype=float)
        vis[r0, c0] = 1.0

        for r in range(nrows):
            for c in range(ncols):
                if r == r0 and c == c0:
                    continue
                dist = math.hypot((c - c0) * cellsize, (r - r0) * cellsize)
                if dist > max_dist:
                    continue
                steps = max(int(max(abs(r - r0), abs(c - c0))), 1)
                target_angle = (float(dem[r, c]) - z0) / dist
                blocked = False
                for s in range(1, steps):
                    rs = int(round(r0 + (r - r0) * s / steps))
                    cs = int(round(c0 + (c - c0) * s / steps))
                    ds = math.hypot((cs - c0) * cellsize, (rs - r0) * cellsize)
                    if ds > 0 and (float(dem[rs, cs]) - z0) / ds > target_angle:
                        blocked = True
                        break
                if not blocked:
                    vis[r, c] = 1.0

        saved = _save_grid_output(vis, xmin, ymin, cellsize, crs_str, out_path, value_name="visible")
        return {
            "engine": "opensource",
            "op": "viewshed",
            "observerCell": [r0, c0],
            "visibleCells": int(np.nansum(vis)),
            "totalCells": int(nrows * ncols),
            "outputPath": saved,
        }

    raise ValueError(f"Unknown headless operation '{operation}'.")


def run_headless_propy_arcpy(python_code: str, timeout_sec: int = 300) -> Dict[str, Any]:
    """Runs ArcPy headlessly via propy.bat without opening the ArcGIS Pro UI."""
    propy = find_propy_bat()
    if not propy:
        raise RuntimeError("ArcGIS Pro headless propy.bat is not installed on this machine.")

    wrapper = (
        "import io, json, sys, traceback\n"
        "code = sys.stdin.read()\n"
        "buf = io.StringIO(); old = sys.stdout; sys.stdout = buf\n"
        "out = {'engine': 'arcpy_headless', 'success': True, 'result': None, 'stdout': '', 'error': None}\n"
        "try:\n"
        "    import arcpy\n"
        "    ns = {'__name__': '__main__', 'arcpy': arcpy}\n"
        "    exec(compile(code, '<headless_arcpy>', 'exec'), ns, ns)\n"
        "    if 'result' in ns:\n"
        "        try: json.dumps(ns['result']); out['result'] = ns['result']\n"
        "        except TypeError: out['result'] = str(ns['result'])\n"
        "except Exception:\n"
        "    out['success'] = False; out['error'] = traceback.format_exc()\n"
        "finally:\n"
        "    sys.stdout = old; out['stdout'] = buf.getvalue().strip()\n"
        "    print(json.dumps(out))\n"
    )
    proc = subprocess.run(
        ["cmd.exe", "/c", propy, "-c", wrapper],
        input=python_code,
        text=True,
        capture_output=True,
        timeout=timeout_sec,
    )
    lines = [ln for ln in (proc.stdout or "").strip().splitlines() if ln.strip().startswith("{")]
    if lines:
        return json.loads(lines[-1])
    raise RuntimeError(f"propy.bat failed (exit={proc.returncode}): {proc.stderr or proc.stdout}")


def execute_dual_engine(
    operation: str,
    params: Dict[str, Any],
    engine: str = "auto",
    bridge_caller: Optional[Callable[[str, Dict[str, Any]], Dict[str, Any]]] = None,
) -> Dict[str, Any]:
    """
    Executes a GIS operation using the requested engine ('auto', 'arcpy', or 'opensource').
    In 'auto' mode:
      - If 'gp_tool' or 'arcpy_code' is explicitly requested AND ArcPy is available & licensed, runs ArcPy.
      - Otherwise (or if ArcPy/extension license is unavailable), runs headlessly via Open-Source GIS
        with zero UI latency, and optionally pushes the output layer to ArcGIS Pro if add_to_map=True.
    """
    eng = (engine or "auto").lower()
    add_to_map = bool(params.get("add_to_map", False))
    fallback_note: Optional[str] = None

    if eng in ("arcpy", "auto") and (params.get("gp_tool") or (eng == "arcpy" and params.get("python_code"))):
        try:
            req_ext = REQUIRED_ARCGIS_EXT.get(operation.lower())
            if params.get("gp_tool") and bridge_caller is not None:
                res = bridge_caller(
                    "arcgis_run_geoprocessing",
                    {
                        "tool_name": params["gp_tool"],
                        "parameters": params.get("gp_parameters", []),
                        "environments": params.get("environments", {}),
                        "add_outputs_to_map": add_to_map,
                    },
                )
                if not res.get("isError"):
                    txt = (res.get("content") or [{}])[0].get("text", "{}")
                    return {"engine": "arcpy_bridge", "gpResult": json.loads(txt) if txt.startswith("{") else txt}
                fallback_note = f"ArcGIS GP returned error ({(res.get('content') or [{}])[0].get('text', '')}); falling back to open-source engine."
                if eng == "arcpy":
                    raise RuntimeError(fallback_note)
            elif params.get("python_code"):
                ext_check = (
                    f"import arcpy\nif {req_ext!r} and arcpy.CheckExtension({req_ext!r}) != 'Available':\n"
                    f"    raise RuntimeError('ArcGIS extension {req_ext} is not licensed on this tier.')\n"
                    if req_ext
                    else ""
                )
                arc_res = run_headless_propy_arcpy(ext_check + params["python_code"])
                if arc_res.get("success"):
                    return arc_res
                fallback_note = f"Headless ArcPy error: {arc_res.get('error')}"
                if eng == "arcpy":
                    raise RuntimeError(fallback_note)
        except Exception as exc:
            if eng == "arcpy":
                raise
            fallback_note = f"ArcPy unavailable/unlicensed ({exc}); executed headlessly with open-source Python GIS."

    out = run_opensource_operation(operation, params)
    if fallback_note:
        out["fallbackNote"] = fallback_note

    if add_to_map and out.get("outputPath") and bridge_caller is not None:
        raw_out = str(out["outputPath"]).split("|layer=")[0]
        add_res = bridge_caller("arcgis_add_layer", {"source_path": raw_out})
        out["addedToProMap"] = not add_res.get("isError", True)

    return out


if __name__ == "__main__":
    # CLI entrypoint so the native Rust MCP binary (arcgis-pro-mcp.exe) can invoke headless jobs on demand
    req = json.loads(sys.stdin.read())
    try:
        res = execute_dual_engine(
            operation=req.get("operation", "inspect"),
            params=req.get("params", {}),
            engine=req.get("engine", "auto"),
        )
        sys.stdout.write(json.dumps({"ok": True, "data": res}) + "\n")
    except Exception as exc:
        sys.stdout.write(json.dumps({"ok": False, "error": str(exc), "trace": traceback.format_exc()}) + "\n")
