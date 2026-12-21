//! Ultra-lightweight (<2 MB RAM, <1 ms startup) native Rust MCP v3.0 stdio server
//! for ArcGIS Pro (VS Code, Claude Desktop / Claude Code, and Antigravity).
//!
//! - Exposes the 6-tool Token-Saving Compact Router (~90% fewer prompt tokens).
//! - Natively indexes & resolves '@' Catalog/GDB/GPKG/Folder/Notebook mentions in Rust.
//! - Natively creates, reads, and edits ArcGIS Notebooks (.ipynb) & Python scripts (.py).
//! - Connects over raw loopback HTTP/1.1 (`std::net::TcpStream`) to `ArcGISProMcpAddIn`
//!   with zero heavy async/TLS dependencies, and spawns `headless_engine.py` on demand
//!   for headless GeoPandas/Shapely/NumPy/ArcPy computation (0 MB idle Python RAM).

use serde_json::{json, Map, Value};
use std::env;
use std::fs;
use std::io::{self, BufRead, Read, Write};
use std::net::{SocketAddr, TcpStream};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::time::Duration;

const GIS_EXTS: &[&str] = &[
    "shp", "gpkg", "geojson", "json", "kml", "kmz", "tif", "tiff", "asc", "img",
    "las", "laz", "csv", "dbf", "lyrx", "sde", "sqlite", "aprx", "ipynb", "py", "pyt", "tbx", "atbx",
];

const SKIP_DIRS: &[&str] = &[
    ".git", "__pycache__", "node_modules", "bin", "obj", "target", ".venv", "venv", "dist",
];

struct Config {
    bridge_host: String,
    bridge_port: u16,
    token: String,
    python_exe: String,
    repo_root: PathBuf,
    search_roots: Vec<PathBuf>,
}

impl Config {
    fn from_env() -> Self {
        let url = env::var("ARCGIS_MCP_URL").unwrap_or_else(|_| "http://127.0.0.1:50550".to_string());
        let stripped = url
            .trim_start_matches("http://")
            .trim_start_matches("https://")
            .trim_end_matches('/');
        let mut hp = stripped.splitn(2, ':');
        let host = hp.next().unwrap_or("127.0.0.1").to_string();
        let port = hp.next().and_then(|p| p.parse::<u16>().ok()).unwrap_or(50550);

        let token = env::var("ARCGIS_MCP_TOKEN").unwrap_or_default();
        let python_exe = env::var("ARCGIS_MCP_PYTHON").unwrap_or_else(|_| "python".to_string());

        let exe_dir = env::current_exe()
            .ok()
            .and_then(|p| p.parent().map(|d| d.to_path_buf()))
            .unwrap_or_else(|| env::current_dir().unwrap_or_else(|_| PathBuf::from(".")));

        // Detect repo root (contains mcp_bridge/headless_engine.py)
        let mut repo_root = env::current_dir().unwrap_or_else(|_| PathBuf::from("."));
        for ancestor in exe_dir.ancestors() {
            if ancestor.join("mcp_bridge").join("headless_engine.py").is_file() {
                repo_root = ancestor.to_path_buf();
                break;
            }
        }

        let mut search_roots = vec![repo_root.clone()];
        if let Ok(cwd) = env::current_dir() {
            if cwd != repo_root {
                search_roots.push(cwd);
            }
        }
        if let Ok(extra) = env::var("ARCGIS_DATA_DIRS") {
            let sep = if cfg!(windows) { ';' } else { ':' };
            for part in extra.split(sep) {
                let p = PathBuf::from(part.trim());
                if p.exists() && !search_roots.contains(&p) {
                    search_roots.push(p);
                }
            }
        }
        if let Ok(home) = env::var("USERPROFILE").or_else(|_| env::var("HOME")) {
            let pro_projects = PathBuf::from(home).join("Documents").join("ArcGIS").join("Projects");
            if pro_projects.is_dir() && !search_roots.contains(&pro_projects) {
                search_roots.push(pro_projects);
            }
        }

        Self {
            bridge_host: host,
            bridge_port: port,
            token,
            python_exe,
            repo_root,
            search_roots,
        }
    }
}

fn http_bridge_request(cfg: &Config, method: &str, path: &str, body: Option<&Value>) -> Result<Value, String> {
    let addr_str = format!("{}:{}", cfg.bridge_host, cfg.bridge_port);
    let addr: SocketAddr = addr_str.parse().map_err(|e| format!("Invalid address {addr_str}: {e}"))?;
    let mut stream = TcpStream::connect_timeout(&addr, Duration::from_millis(1500))
        .map_err(|e| format!("Bridge offline at {addr_str}: {e}"))?;
    let _ = stream.set_read_timeout(Some(Duration::from_secs(300)));
    let _ = stream.set_write_timeout(Some(Duration::from_secs(30)));

    let payload = body.map(|b| serde_json::to_vec(b).unwrap_or_default()).unwrap_or_default();
    let mut req = format!(
        "{method} {path} HTTP/1.1\r\nHost: {host}:{port}\r\nConnection: close\r\n",
        host = cfg.bridge_host,
        port = cfg.bridge_port
    );
    if !cfg.token.is_empty() {
        req.push_str(&format!("X-MCP-Token: {}\r\n", cfg.token));
    }
    if body.is_some() {
        req.push_str("Content-Type: application/json\r\n");
        req.push_str(&format!("Content-Length: {}\r\n", payload.len()));
    }
    req.push_str("\r\n");

    stream.write_all(req.as_bytes()).map_err(|e| e.to_string())?;
    if !payload.is_empty() {
        stream.write_all(&payload).map_err(|e| e.to_string())?;
    }

    let mut raw = Vec::new();
    stream.read_to_end(&mut raw).map_err(|e| e.to_string())?;
    let text = String::from_utf8_lossy(&raw);
    let (_, resp_body) = text.split_once("\r\n\r\n").ok_or_else(|| "Malformed HTTP response".to_string())?;
    serde_json::from_str(resp_body.trim()).map_err(|e| format!("Invalid bridge JSON: {e} ({resp_body})"))
}

fn scan_catalog(roots: &[PathBuf], query: &str, limit: usize) -> Vec<Value> {
    let q = query.trim().trim_start_matches('@').trim_start_matches('/').to_lowercase();
    let mut out = Vec::new();

    fn walk(dir: &Path, root: &Path, depth: usize, q: &str, limit: usize, out: &mut Vec<Value>) {
        if out.len() >= limit || depth > 4 {
            return;
        }
        let entries = match fs::read_dir(dir) {
            Ok(rd) => rd,
            Err(_) => return,
        };
        for entry in entries.flatten() {
            if out.len() >= limit {
                return;
            }
            let path = entry.path();
            let fname = entry.file_name().to_string_lossy().to_string();
            let fname_low = fname.to_lowercase();
            if SKIP_DIRS.contains(&fname_low.as_str()) {
                continue;
            }
            let ext = path
                .extension()
                .map(|e| e.to_string_lossy().to_lowercase())
                .unwrap_or_default();

            if path.is_dir() {
                if ext == "gdb" {
                    if q.is_empty() || fname_low.contains(q) || q == "gdb" {
                        out.push(json!({
                            "mention": format!("@gdb/{fname}"),
                            "kind": "geodatabase",
                            "name": fname,
                            "path": path.to_string_lossy()
                        }));
                    }
                } else {
                    walk(&path, root, depth + 1, q, limit, out);
                }
                continue;
            }

            if !GIS_EXTS.contains(&ext.as_str()) {
                continue;
            }
            let rel = path
                .strip_prefix(root)
                .unwrap_or(&path)
                .to_string_lossy()
                .replace('\\', "/");
            let (kind, mention) = match ext.as_str() {
                "ipynb" => ("notebook", format!("@notebook/{fname}")),
                "py" | "pyt" => ("script", format!("@script/{fname}")),
                "gpkg" | "sqlite" | "sde" => ("database", format!("@db/{fname}")),
                _ => ("dataset", format!("@catalog/{rel}")),
            };
            if q.is_empty() || fname_low.contains(q) || rel.to_lowercase().contains(q) || mention.to_lowercase().contains(q) {
                out.push(json!({
                    "mention": mention,
                    "kind": kind,
                    "name": fname,
                    "path": path.to_string_lossy()
                }));
            }
        }
    }

    for r in roots {
        walk(r, r, 0, &q, limit, &mut out);
        if out.len() >= limit {
            break;
        }
    }
    out
}

fn resolve_at_token(cfg: &Config, val: &str) -> String {
    let s = val.trim();
    if !s.starts_with('@') || s.len() <= 1 {
        return val.to_string();
    }
    let token = &s[1..];
    if Path::new(token).exists() {
        return token.to_string();
    }

    let norm = token.replace('\\', "/");
    let (prefix, rest) = match norm.split_once('/') {
        Some((p, r)) => (p.to_lowercase(), r),
        None => (String::new(), norm.as_str()),
    };

    if prefix == "layer" && !rest.is_empty() {
        return rest.to_string();
    }

    // GeoPackage sub-layer syntax: @db/city.gpkg/roads -> C:\...\city.gpkg|layer=roads
    let gpkg_probe = if prefix == "db" { rest } else { norm.as_str() };
    if let Some(idx) = gpkg_probe.to_lowercase().find(".gpkg/") {
        let file_part = &gpkg_probe[..idx + 5];
        let lyr_part = &gpkg_probe[idx + 6..];
        let resolved_file = resolve_at_token(cfg, &format!("@{file_part}"));
        return format!("{resolved_file}|layer={lyr_part}");
    }

    let rel_candidate = if matches!(prefix.as_str(), "catalog" | "notebook" | "script" | "db" | "out" | "output") && !rest.is_empty() {
        rest
    } else {
        norm.as_str()
    };

    for root in &cfg.search_roots {
        let direct = root.join(rel_candidate);
        if direct.exists() {
            return direct.to_string_lossy().to_string();
        }
    }

    let target_name = Path::new(rel_candidate)
        .file_name()
        .map(|n| n.to_string_lossy().to_lowercase())
        .unwrap_or_else(|| rel_candidate.to_lowercase());
    let matches = scan_catalog(&cfg.search_roots, &target_name, 15);
    for m in &matches {
        if m["name"].as_str().map(|n| n.to_lowercase()) == Some(target_name.clone()) {
            if let Some(p) = m["path"].as_str() {
                return p.to_string();
            }
        }
    }
    if let Some(first_path) = matches.first().and_then(|m| m["path"].as_str()) {
        return first_path.to_string();
    }

    if matches!(prefix.as_str(), "notebook" | "script" | "out" | "output") && !rest.is_empty() {
        return cfg.repo_root.join(rest).to_string_lossy().to_string();
    }

    val.to_string()
}

fn resolve_value(cfg: &Config, v: &Value) -> Value {
    match v {
        Value::String(s) => Value::String(resolve_at_token(cfg, s)),
        Value::Array(arr) => Value::Array(arr.iter().map(|x| resolve_value(cfg, x)).collect()),
        Value::Object(map) => {
            let mut out = Map::new();
            for (k, val) in map {
                out.insert(k.clone(), resolve_value(cfg, val));
            }
            Value::Object(out)
        }
        _ => v.clone(),
    }
}

fn delegate_to_python_router(cfg: &Config, tool_name: &str, args: &Value) -> Value {
    let script = cfg.repo_root.join("mcp_bridge").join("server.py");
    let rpc_req = json!({
        "jsonrpc": "2.0",
        "id": 1,
        "method": "tools/call",
        "params": { "name": tool_name, "arguments": args }
    });

    let mut child = match Command::new(&cfg.python_exe)
        .arg(&script)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
    {
        Ok(c) => c,
        Err(e) => {
            return json!({
                "content": [{ "type": "text", "text": format!("Failed to spawn Python worker '{}': {e}", cfg.python_exe) }],
                "isError": true
            });
        }
    };

    if let Some(mut stdin) = child.stdin.take() {
        let _ = writeln!(stdin, "{}", rpc_req);
    }

    match child.wait_with_output() {
        Ok(out) => {
            let text = String::from_utf8_lossy(&out.stdout);
            for line in text.lines() {
                if let Ok(v) = serde_json::from_str::<Value>(line) {
                    if let Some(res) = v.get("result") {
                        return res.clone();
                    }
                }
            }
            json!({
                "content": [{ "type": "text", "text": format!("Worker returned empty response: {text}") }],
                "isError": true
            })
        }
        Err(e) => json!({
            "content": [{ "type": "text", "text": format!("Worker error: {e}") }],
            "isError": true
        }),
    }
}

fn native_notebook_read_or_edit(cfg: &Config, args: &Value) -> Option<Value> {
    let op = args.get("op").and_then(|v| v.as_str())?;
    if !matches!(op, "list" | "read" | "append_cell") {
        return None;
    }
    if op == "list" {
        let q = args.get("query").and_then(|v| v.as_str()).unwrap_or("");
        let items: Vec<Value> = scan_catalog(&cfg.search_roots, q, 60)
            .into_iter()
            .filter(|i| matches!(i["kind"].as_str(), Some("notebook") | Some("script")))
            .collect();
        return Some(json!({
            "content": [{ "type": "text", "text": json!({ "count": items.len(), "items": items }).to_string() }],
            "isError": false
        }));
    }

    let raw_p = args.get("path").and_then(|v| v.as_str())?;
    let resolved = resolve_at_token(cfg, raw_p);
    let path = Path::new(&resolved);
    if path.extension().and_then(|e| e.to_str()).map(|s| s.to_lowercase()).as_deref() != Some("ipynb") {
        return None;
    }

    let content = fs::read_to_string(path).ok()?;
    let mut nb: Value = serde_json::from_str(&content).ok()?;

    if op == "read" {
        let cells = nb.get("cells").and_then(|c| c.as_array())?;
        let summary: Vec<Value> = cells
            .iter()
            .enumerate()
            .map(|(i, c)| {
                let src = match c.get("source") {
                    Some(Value::Array(lines)) => lines.iter().filter_map(|l| l.as_str()).collect::<String>(),
                    Some(Value::String(s)) => s.clone(),
                    _ => String::new(),
                };
                json!({ "index": i, "type": c.get("cell_type"), "source": src })
            })
            .collect();
        return Some(json!({
            "content": [{ "type": "text", "text": json!({ "path": resolved, "cellCount": summary.len(), "cells": summary }).to_string() }],
            "isError": false
        }));
    }

    if op == "append_cell" {
        let ctype = args.get("cell_type").and_then(|v| v.as_str()).unwrap_or("code");
        let code = args.get("code").and_then(|v| v.as_str()).unwrap_or("");
        let lines: Vec<Value> = code.split_inclusive('\n').map(|l| Value::String(l.to_string())).collect();
        let new_cell = if ctype == "markdown" {
            json!({ "cell_type": "markdown", "metadata": {}, "source": lines })
        } else {
            json!({ "cell_type": "code", "execution_count": null, "metadata": {}, "outputs": [], "source": lines })
        };
        if let Some(arr) = nb.get_mut("cells").and_then(|c| c.as_array_mut()) {
            arr.push(new_cell);
            let idx = arr.len() - 1;
            if fs::write(path, serde_json::to_string_pretty(&nb).unwrap_or_default()).is_ok() {
                return Some(json!({
                    "content": [{ "type": "text", "text": json!({ "path": resolved, "appendedIndex": idx }).to_string() }],
                    "isError": false
                }));
            }
        }
    }
    None
}

fn compact_tools_schema() -> Value {
    json!([
        {
            "name": "arcgis_hub",
            "description": "Token-saving gateway to all 42 live ArcGIS Pro tools (2D/3D scenes, symbology, labels, CIM JSON, editing, GP toolboxes, in-process ArcPy, screenshots). op='help'|'schema'|'call'|'batch'. Supports @mentions.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "op": { "type": "string", "enum": ["help", "schema", "call", "batch"] },
                    "tool": { "type": "string" },
                    "args": { "type": "object" },
                    "steps": { "type": "array", "items": { "type": "object" } }
                },
                "required": ["op"]
            }
        },
        {
            "name": "arcgis_catalog",
            "description": "Browse, search, inspect, connect, or add datasets, databases (.gdb, .sde, .gpkg), and folders using '@' mentions (@gdb/Persil, @db/city.gpkg/roads, @catalog/dem.tif).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "op": { "type": "string", "enum": ["search", "inspect", "add", "connect"] },
                    "target": { "type": "string" },
                    "group_layer": { "type": "string" }
                },
                "required": ["op"]
            }
        },
        {
            "name": "arcgis_headless",
            "description": "Headless Dual-Engine GIS processor (auto-routes between ArcPy and Open-Source GeoPandas/Shapely/NumPy without UI freeze).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "op": { "type": "string", "enum": ["inspect", "buffer", "clip", "intersect", "union", "difference", "dissolve", "spatial_join", "nearest_join", "reproject", "centroid", "convex_hull", "voronoi", "simplify", "query_filter", "calculate_field", "idw", "kriging", "terrain", "viewshed", "custom_python", "capabilities"] },
                    "engine": { "type": "string", "enum": ["auto", "arcpy", "opensource"] },
                    "input_path": { "type": "string" },
                    "output_path": { "type": "string" },
                    "params": { "type": "object" },
                    "add_to_map": { "type": "boolean" }
                },
                "required": ["op"]
            }
        },
        {
            "name": "arcgis_notebook",
            "description": "Create, read, write/edit cells, and execute ArcGIS Notebooks (.ipynb) & Python scripts (.py/.pyt), saving outputs into cells and opening in ArcGIS Pro.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "op": { "type": "string", "enum": ["list", "read", "create", "append_cell", "insert_cell", "edit_cell", "delete_cell", "run_cell", "run_all", "open_in_pro", "write_script", "patch_script", "run_script"] },
                    "path": { "type": "string" },
                    "cell_index": { "type": "integer" },
                    "cell_type": { "type": "string", "enum": ["code", "markdown"] },
                    "code": { "type": "string" },
                    "backend": { "type": "string", "enum": ["auto", "pro_live", "propy_headless", "opensource"] },
                    "params": { "type": "object" }
                },
                "required": ["op"]
            }
        },
        {
            "name": "arcgis_layout",
            "description": "Build, preview (multimodal PNG), and export ArcGIS Pro Layouts. op='quick_layout' builds neatline + map frame + title + legend + north arrow + scale bar in 1 call.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "op": { "type": "string", "enum": ["quick_layout", "create", "elements", "add", "modify", "preview", "export"] },
                    "layout_name": { "type": "string" },
                    "paper_size": { "type": "string" },
                    "orientation": { "type": "string" },
                    "title": { "type": "string" },
                    "output_path": { "type": "string" },
                    "params": { "type": "object" }
                },
                "required": ["op"]
            }
        },
        {
            "name": "arcgis_slash",
            "description": "Execute '/' commands with '@' mentions, e.g. '/search banjir', '/add @gdb/Persil', '/buffer @roads.shp 100 @out/buf.gpkg'.",
            "inputSchema": {
                "type": "object",
                "properties": { "command": { "type": "string" } },
                "required": ["command"]
            }
        }
    ])
}

fn handle_tool_call(cfg: &Config, name: &str, args: &Value) -> Value {
    match name {
        "arcgis_catalog" => {
            let op = args.get("op").and_then(|v| v.as_str()).unwrap_or("search");
            let target = args.get("target").and_then(|v| v.as_str()).unwrap_or("");
            if op == "search" {
                let local = scan_catalog(&cfg.search_roots, target, 60);
                let pro = http_bridge_request(cfg, "POST", "/call", Some(&json!({
                    "name": "arcgis_catalog_items",
                    "arguments": { "query": target, "limit": 60 }
                }))).ok();
                return json!({
                    "content": [{ "type": "text", "text": json!({ "query": target, "localItems": local, "proCatalog": pro }).to_string() }],
                    "isError": false
                });
            }
            if op == "add" || op == "connect" {
                let resolved = resolve_at_token(cfg, target);
                let clean_path = resolved.split("|layer=").next().unwrap_or(&resolved);
                let bridge_tool = if op == "add" { "arcgis_add_layer" } else { "arcgis_catalog_connect" };
                let key = if op == "add" { "source_path" } else { "path" };
                return match http_bridge_request(cfg, "POST", "/call", Some(&json!({
                    "name": bridge_tool,
                    "arguments": { key: clean_path, "group_layer": args.get("group_layer") }
                }))) {
                    Ok(v) => v,
                    Err(e) => json!({ "content": [{ "type": "text", "text": e }], "isError": true }),
                };
            }
            delegate_to_python_router(cfg, name, args)
        }
        "arcgis_notebook" => {
            if let Some(fast_res) = native_notebook_read_or_edit(cfg, args) {
                return fast_res;
            }
            delegate_to_python_router(cfg, name, args)
        }
        "arcgis_hub" => {
            let op = args.get("op").and_then(|v| v.as_str()).unwrap_or("help");
            if op == "call" {
                if let Some(tname) = args.get("tool").and_then(|v| v.as_str()) {
                    if tname.starts_with("arcgis_") {
                        let resolved_args = args.get("args").map(|a| resolve_value(cfg, a)).unwrap_or_else(|| json!({}));
                        if let Ok(res) = http_bridge_request(cfg, "POST", "/call", Some(&json!({
                            "name": tname,
                            "arguments": resolved_args
                        }))) {
                            return res;
                        }
                    }
                }
            }
            delegate_to_python_router(cfg, name, args)
        }
        _ => delegate_to_python_router(cfg, name, args),
    }
}

fn handle_rpc(cfg: &Config, msg: &Value) -> Option<Value> {
    let id = msg.get("id")?.clone();
    if id.is_null() {
        return None;
    }
    let method = msg.get("method").and_then(|m| m.as_str()).unwrap_or("");
    let params = msg.get("params").cloned().unwrap_or_else(|| json!({}));

    let result = match method {
        "initialize" => {
            let ver = params.get("protocolVersion").and_then(|v| v.as_str()).unwrap_or("2024-11-05");
            json!({
                "protocolVersion": ver,
                "capabilities": {
                    "tools": { "listChanged": false },
                    "resources": { "listChanged": false },
                    "prompts": { "listChanged": false }
                },
                "serverInfo": { "name": "arcgis-pro-mcp-rs", "version": "3.0.0" }
            })
        }
        "ping" => json!({}),
        "tools/list" => json!({ "tools": compact_tools_schema() }),
        "tools/call" => {
            let tname = params.get("name").and_then(|v| v.as_str()).unwrap_or("");
            let targs = params.get("arguments").cloned().unwrap_or_else(|| json!({}));
            handle_tool_call(cfg, tname, &targs)
        }
        "resources/list" => {
            let items: Vec<Value> = scan_catalog(&cfg.search_roots, "", 30)
                .into_iter()
                .map(|i| {
                    let mention = i["mention"].as_str().unwrap_or("@item");
                    json!({
                        "uri": format!("arcgis://item/{mention}"),
                        "name": format!("{mention} ({})", i["kind"].as_str().unwrap_or("file")),
                        "mimeType": "application/json",
                        "description": i["path"]
                    })
                })
                .collect();
            json!({ "resources": items })
        }
        "resources/templates/list" => json!({
            "resourceTemplates": [
                { "uriTemplate": "arcgis://catalog/{query}", "name": "Search Catalog (@catalog)", "mimeType": "application/json" },
                { "uriTemplate": "arcgis://notebook/{name}", "name": "Read ArcGIS Notebook (@notebook)", "mimeType": "application/json" }
            ]
        }),
        "resources/read" => {
            let uri = params.get("uri").and_then(|v| v.as_str()).unwrap_or("");
            if let Some(q) = uri.strip_prefix("arcgis://catalog/") {
                let items = scan_catalog(&cfg.search_roots, q, 50);
                json!({ "contents": [{ "uri": uri, "mimeType": "application/json", "text": json!({ "items": items }).to_string() }] })
            } else {
                let resolved = resolve_at_token(cfg, uri.trim_start_matches("arcgis://item/"));
                json!({ "contents": [{ "uri": uri, "mimeType": "application/json", "text": json!({ "resolvedPath": resolved }).to_string() }] })
            }
        }
        "prompts/list" => json!({
            "prompts": [
                { "name": "add", "description": "Add @dataset or @gdb table from Catalog to Map", "arguments": [{ "name": "target", "required": true }] },
                { "name": "catalog", "description": "Search Catalog Pane databases & folders", "arguments": [{ "name": "query", "required": false }] },
                { "name": "headless", "description": "Run headless GIS analysis (ArcPy / Open-Source fallback)", "arguments": [{ "name": "task", "required": true }] },
                { "name": "notebook", "description": "Write & run code in an ArcGIS Notebook (.ipynb) or script (.py)", "arguments": [{ "name": "notebook", "required": true }, { "name": "goal", "required": true }] },
                { "name": "layout", "description": "Generate 1-call publication layout & PDF", "arguments": [{ "name": "title", "required": true }] }
            ]
        }),
        "prompts/get" => {
            let pname = params.get("name").and_then(|v| v.as_str()).unwrap_or("catalog");
            let pargs = params.get("arguments").cloned().unwrap_or_else(|| json!({}));
            json!({
                "description": format!("/{pname}"),
                "messages": [{
                    "role": "user",
                    "content": { "type": "text", "text": format!("Run /{pname} workflow using compact ArcGIS MCP tools with arguments: {pargs}") }
                }]
            })
        }
        _ => {
            return Some(json!({
                "jsonrpc": "2.0",
                "id": id,
                "error": { "code": -32601, "message": format!("Method not found: {method}") }
            }));
        }
    };

    Some(json!({ "jsonrpc": "2.0", "id": id, "result": result }))
}

fn main() {
    let cfg = Config::from_env();
    let stdin = io::stdin();
    let mut stdout = io::stdout();

    for line in stdin.lock().lines().map_while(Result::ok) {
        let trimmed = line.trim();
        if trimmed.is_empty() {
            continue;
        }
        let msg: Value = match serde_json::from_str(trimmed) {
            Ok(v) => v,
            Err(_) => continue,
        };
        if let Some(resp) = handle_rpc(&cfg, &msg) {
            let _ = writeln!(stdout, "{}", resp);
            let _ = stdout.flush();
        }
    }
}
