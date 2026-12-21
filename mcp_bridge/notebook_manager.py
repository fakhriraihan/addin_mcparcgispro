"""
ArcGIS Notebook (.ipynb) & Python Script (.py / .pyt) Studio for ArcGIS Pro MCP v3.0.

Enables VS Code, Claude, and Antigravity to discover, create, read, edit cells,
patch scripts, execute cells (live in ArcGIS Pro or headless via ArcPy/Open-Source GIS),
persist Jupyter cell outputs back into .ipynb files, and open notebooks in ArcGIS Pro UI.
"""

from __future__ import annotations

import io
import json
import os
import sys
import traceback
import uuid
from pathlib import Path
from typing import Any, Callable, Dict, List, Optional

from headless_engine import run_headless_propy_arcpy


ARCGIS_NOTEBOOK_METADATA = {
    "kernelspec": {
        "display_name": "ArcGISPro",
        "language": "python",
        "name": "arcgispro-py3",
    },
    "language_info": {
        "codemirror_mode": {"name": "ipython", "version": 3},
        "file_extension": ".py",
        "mimetype": "text/x-python",
        "name": "python",
        "nbconvert_exporter": "python",
        "pygments_lexer": "ipython3",
    },
}


def _to_source_lines(text: str) -> List[str]:
    if not text:
        return []
    lines = text.splitlines(keepends=True)
    return lines


def _join_source(src: Any) -> str:
    if isinstance(src, list):
        return "".join(src)
    return str(src or "")


def _make_cell(cell_type: str, source: str) -> Dict[str, Any]:
    ctype = "markdown" if cell_type.lower() in ("markdown", "md") else "code"
    cell: Dict[str, Any] = {
        "id": uuid.uuid4().hex[:8],
        "cell_type": ctype,
        "metadata": {},
        "source": _to_source_lines(source),
    }
    if ctype == "code":
        cell["execution_count"] = None
        cell["outputs"] = []
    return cell


def _load_ipynb(path: Path) -> Dict[str, Any]:
    if not path.is_file():
        raise FileNotFoundError(f"Notebook not found: {path}")
    return json.loads(path.read_text(encoding="utf-8"))


def _save_ipynb(path: Path, nb: Dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(nb, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")


def _execute_code_snippet(
    code: str,
    backend: str,
    shared_ns: Dict[str, Any],
    bridge_caller: Optional[Callable[[str, Dict[str, Any]], Dict[str, Any]]] = None,
) -> Dict[str, Any]:
    """
    Executes code on:
      - 'pro_live': inside ArcGISPro.exe (live `arcpy.mp.ArcGISProject('CURRENT')`)
      - 'propy_headless': external `propy.bat`
      - 'opensource': in-process Python with GeoPandas/Shapely/NumPy/PyProj & shared cell namespace
      - 'auto': tries pro_live if bridge is online & code imports arcpy, else opensource
    """
    b = (backend or "auto").lower()
    uses_arcpy = "arcpy" in code or "aprx" in code

    if b == "pro_live" or (b == "auto" and uses_arcpy and bridge_caller is not None):
        if bridge_caller is not None:
            res = bridge_caller("arcgis_execute_arcpy", {"python_code": code, "mode": "in_process"})
            txt = (res.get("content") or [{}])[0].get("text", "")
            try:
                parsed = json.loads(txt)
                if isinstance(parsed, dict) and "success" in parsed:
                    return {
                        "backend": "pro_live",
                        "ok": bool(parsed.get("success")),
                        "stdout": parsed.get("stdout", ""),
                        "result": parsed.get("result"),
                        "error": parsed.get("error"),
                    }
            except json.JSONDecodeError:
                pass
            if not res.get("isError"):
                return {"backend": "pro_live", "ok": True, "stdout": txt, "result": None, "error": None}
            if b == "pro_live":
                return {"backend": "pro_live", "ok": False, "stdout": "", "result": None, "error": txt}

    if b == "propy_headless":
        arc_res = run_headless_propy_arcpy(code)
        return {
            "backend": "propy_headless",
            "ok": bool(arc_res.get("success")),
            "stdout": arc_res.get("stdout", ""),
            "result": arc_res.get("result"),
            "error": arc_res.get("error"),
        }

    # Headless Open-Source Python (maintains shared_ns across cells in run_all!)
    stdout_buf = io.StringIO()
    old_out = sys.stdout
    sys.stdout = stdout_buf
    try:
        for alias, mod_name in (("np", "numpy"), ("gpd", "geopandas"), ("shapely", "shapely"), ("pyproj", "pyproj")):
            if alias not in shared_ns:
                try:
                    shared_ns[alias] = __import__(mod_name)
                except ImportError:
                    pass

        # Evaluate last expression automatically if possible (Jupyter-like display!)
        lines = code.rstrip().splitlines()
        result_val = None
        if lines:
            try:
                # Check if entire snippet is a single expression
                compiled_expr = compile(code, "<notebook_cell>", "eval")
                result_val = eval(compiled_expr, shared_ns, shared_ns)
            except SyntaxError:
                exec(compile(code, "<notebook_cell>", "exec"), shared_ns, shared_ns)
                result_val = shared_ns.get("result")
        return {
            "backend": "opensource",
            "ok": True,
            "stdout": stdout_buf.getvalue(),
            "result": None if result_val is None else str(result_val),
            "error": None,
        }
    except Exception:
        return {
            "backend": "opensource",
            "ok": False,
            "stdout": stdout_buf.getvalue(),
            "result": None,
            "error": traceback.format_exc(),
        }
    finally:
        sys.stdout = old_out


def _build_jupyter_outputs(exec_res: Dict[str, Any], exec_count: int) -> List[Dict[str, Any]]:
    outputs: List[Dict[str, Any]] = []
    if exec_res.get("stdout"):
        outputs.append(
            {
                "output_type": "stream",
                "name": "stdout",
                "text": _to_source_lines(exec_res["stdout"]),
            }
        )
    if exec_res.get("ok") and exec_res.get("result") is not None:
        outputs.append(
            {
                "output_type": "execute_result",
                "execution_count": exec_count,
                "data": {"text/plain": _to_source_lines(str(exec_res["result"]))},
                "metadata": {},
            }
        )
    if not exec_res.get("ok") and exec_res.get("error"):
        err_text = str(exec_res["error"])
        outputs.append(
            {
                "output_type": "error",
                "ename": "ExecutionError",
                "evalue": err_text.splitlines()[-1] if err_text.splitlines() else "Error",
                "traceback": err_text.splitlines(),
            }
        )
    return outputs


def handle_notebook_operation(
    op: str,
    params: Dict[str, Any],
    search_roots: List[Path],
    bridge_caller: Optional[Callable[[str, Dict[str, Any]], Dict[str, Any]]] = None,
) -> Dict[str, Any]:
    action = op.lower().strip()

    if action == "list":
        found: List[Dict[str, Any]] = []
        seen = set()
        query = (params.get("query") or "").lower().lstrip("@/")
        for root in search_roots:
            if not root.exists():
                continue
            for ext in ("*.ipynb", "*.py", "*.pyt"):
                for p in root.rglob(ext):
                    # Skip venv / .git / build / __pycache__
                    parts_lower = {pt.lower() for pt in p.parts}
                    if parts_lower & {".git", "__pycache__", "node_modules", "bin", "obj", "target", ".venv", "venv"}:
                        continue
                    norm = str(p.resolve())
                    if norm.lower() in seen:
                        continue
                    if query and query not in p.name.lower() and query not in norm.lower():
                        continue
                    seen.add(norm.lower())
                    kind = "notebook" if p.suffix.lower() == ".ipynb" else "script"
                    found.append(
                        {
                            "mention": f"@{kind}/{p.name}",
                            "name": p.name,
                            "kind": kind,
                            "path": norm,
                        }
                    )
                    if len(found) >= int(params.get("limit", 50)):
                        break
        return {"count": len(found), "items": found}

    raw_path = params.get("path") or params.get("notebook_path")
    if not raw_path:
        raise ValueError("Missing 'path' parameter (accepts file path or @notebook/<name> / @script/<name>).")
    target = Path(raw_path)

    # --- Python Script (.py / .pyt) operations ---
    if target.suffix.lower() in (".py", ".pyt") or action in ("write_script", "patch_script", "run_script"):
        if action == "read":
            if not target.is_file():
                raise FileNotFoundError(f"Script not found: {target}")
            lines = target.read_text(encoding="utf-8").splitlines()
            start = max(1, int(params.get("start_line", 1)))
            end = min(len(lines), int(params.get("end_line", min(len(lines), start + 199))))
            snippet = "\n".join(f"{i}: {lines[i - 1]}" for i in range(start, end + 1))
            return {"path": str(target), "totalLines": len(lines), "range": [start, end], "content": snippet}

        if action in ("create", "write_script"):
            code = params.get("code") or params.get("source") or ""
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(code, encoding="utf-8")
            return {"written": str(target), "bytes": len(code.encode("utf-8"))}

        if action == "patch_script":
            old_text = params["target_text"]
            new_text = params.get("replacement_text", "")
            content = target.read_text(encoding="utf-8")
            if old_text not in content:
                raise ValueError("target_text not found in script.")
            updated = content.replace(old_text, new_text, 1)
            target.write_text(updated, encoding="utf-8")
            return {"patched": str(target)}

        if action in ("run_script", "run_all", "run_cell"):
            code = target.read_text(encoding="utf-8")
            exec_res = _execute_code_snippet(code, params.get("backend", "auto"), {}, bridge_caller)
            return {"path": str(target), **exec_res}

    # --- ArcGIS Notebook (.ipynb) operations ---
    if action == "create":
        title = params.get("title") or target.stem.replace("_", " ").title()
        cells = [_make_cell("markdown", f"# {title}\nGenerated & connected via ArcGIS Pro MCP.")]
        for c in params.get("cells") or []:
            if isinstance(c, dict):
                cells.append(_make_cell(c.get("cell_type", "code"), c.get("source", "")))
            elif isinstance(c, str):
                cells.append(_make_cell("code", c))
        if params.get("code"):
            cells.append(_make_cell("code", params["code"]))

        nb = {
            "cells": cells,
            "metadata": ARCGIS_NOTEBOOK_METADATA,
            "nbformat": 4,
            "nbformat_minor": 5,
        }
        _save_ipynb(target, nb)

        opened = False
        if params.get("open_in_pro", False) and bridge_caller is not None:
            res = bridge_caller("arcgis_open_notebook_in_pro", {"notebook_path": str(target.resolve())})
            opened = not res.get("isError", True)

        return {"created": str(target.resolve()), "cellCount": len(cells), "openedInPro": opened}

    if action == "open_in_pro":
        if bridge_caller is None:
            raise RuntimeError("Bridge caller unavailable.")
        res = bridge_caller("arcgis_open_notebook_in_pro", {"notebook_path": str(target.resolve())})
        return {"notebook": str(target.resolve()), "bridgeResponse": res}

    nb = _load_ipynb(target)
    cells: List[Dict[str, Any]] = nb.setdefault("cells", [])

    if action == "read":
        full = bool(params.get("full", False))
        cell_idx = params.get("cell_index")
        items = []
        for idx, c in enumerate(cells):
            if cell_idx is not None and idx != int(cell_idx):
                continue
            src = _join_source(c.get("source"))
            preview = src if (full or cell_idx is not None) else (src[:160] + ("..." if len(src) > 160 else ""))
            entry: Dict[str, Any] = {
                "index": idx,
                "type": c.get("cell_type"),
                "execCount": c.get("execution_count"),
                "source": preview,
            }
            if (full or cell_idx is not None) and c.get("outputs"):
                out_texts = []
                for o in c["outputs"]:
                    if "text" in o:
                        out_texts.append(_join_source(o["text"]).strip())
                    elif "data" in o and "text/plain" in o["data"]:
                        out_texts.append(_join_source(o["data"]["text/plain"]).strip())
                    elif "evalue" in o:
                        out_texts.append(f"ERROR: {o['evalue']}")
                entry["outputs"] = out_texts
            items.append(entry)
        return {"path": str(target), "cellCount": len(cells), "cells": items}

    if action == "append_cell":
        ctype = params.get("cell_type", "code")
        src = params.get("source") or params.get("code") or ""
        new_cell = _make_cell(ctype, src)
        cells.append(new_cell)
        _save_ipynb(target, nb)
        return {"path": str(target), "appendedIndex": len(cells) - 1, "cellType": new_cell["cell_type"]}

    if action == "insert_cell":
        idx = max(0, min(len(cells), int(params.get("cell_index", len(cells)))))
        ctype = params.get("cell_type", "code")
        src = params.get("source") or params.get("code") or ""
        new_cell = _make_cell(ctype, src)
        cells.insert(idx, new_cell)
        _save_ipynb(target, nb)
        return {"path": str(target), "insertedIndex": idx, "cellCount": len(cells)}

    if action == "edit_cell":
        idx = int(params["cell_index"])
        if idx < 0 or idx >= len(cells):
            raise IndexError(f"cell_index {idx} out of range (0..{len(cells) - 1}).")
        src = params.get("source") if params.get("source") is not None else (params.get("code") or "")
        cells[idx]["source"] = _to_source_lines(src)
        if params.get("cell_type"):
            cells[idx]["cell_type"] = "markdown" if params["cell_type"].lower() in ("markdown", "md") else "code"
        _save_ipynb(target, nb)
        return {"path": str(target), "editedIndex": idx}

    if action == "delete_cell":
        idx = int(params["cell_index"])
        if idx < 0 or idx >= len(cells):
            raise IndexError(f"cell_index {idx} out of range (0..{len(cells) - 1}).")
        removed = cells.pop(idx)
        _save_ipynb(target, nb)
        return {"path": str(target), "deletedIndex": idx, "deletedType": removed.get("cell_type"), "cellCount": len(cells)}

    if action in ("run_cell", "run_all"):
        backend = params.get("backend", "auto")
        shared_ns: Dict[str, Any] = {"__name__": "__main__"}
        indices = [int(params["cell_index"])] if action == "run_cell" else list(range(len(cells)))
        max_exec = max([c.get("execution_count") or 0 for c in cells] + [0])

        run_summaries = []
        for idx in indices:
            if idx < 0 or idx >= len(cells):
                raise IndexError(f"cell_index {idx} out of range.")
            cell = cells[idx]
            if cell.get("cell_type") != "code":
                continue
            code = _join_source(cell.get("source"))
            if not code.strip():
                continue

            max_exec += 1
            exec_res = _execute_code_snippet(code, backend, shared_ns, bridge_caller)
            cell["execution_count"] = max_exec
            cell["outputs"] = _build_jupyter_outputs(exec_res, max_exec)
            run_summaries.append(
                {
                    "cellIndex": idx,
                    "backend": exec_res["backend"],
                    "ok": exec_res["ok"],
                    "stdout": exec_res["stdout"].strip(),
                    "result": exec_res["result"],
                    "error": exec_res["error"],
                }
            )
            if not exec_res["ok"] and params.get("stop_on_error", True):
                break

        _save_ipynb(target, nb)
        return {"path": str(target), "executedCells": len(run_summaries), "results": run_summaries}

    raise ValueError(
        f"Unsupported notebook/script action '{op}'. Use list, read, create, append_cell, insert_cell, edit_cell, delete_cell, run_cell, run_all, open_in_pro, write_script, patch_script, or run_script."
    )
