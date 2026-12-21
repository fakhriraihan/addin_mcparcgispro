import json
import os
import re
import subprocess
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import geopandas as gpd
from shapely.geometry import Point

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT / "scripts"))
sys.path.insert(0, str(REPO_ROOT / "mcp_bridge"))

import configure_clients  # noqa: E402
from tool_catalog import FALLBACK_PROMPTS, FALLBACK_RESOURCES, FALLBACK_TOOLS  # noqa: E402


class MockBridgeHandler(BaseHTTPRequestHandler):
    expected_token = ""
    last_calls = []

    def log_message(self, format, *args):
        pass

    def _check_auth(self):
        if self.expected_token and self.headers.get("X-MCP-Token") != self.expected_token:
            self._send_json(401, {"error": "Unauthorized"})
            return False
        return True

    def do_GET(self):
        if not self._check_auth():
            return
        if self.path == "/health":
            self._send_json(200, {"status": "ok", "service": "MockArcGISPro", "version": "3.0.0"})
        elif self.path == "/tools":
            self._send_json(200, {"tools": FALLBACK_TOOLS})
        elif self.path == "/resources":
            self._send_json(200, {"resources": FALLBACK_RESOURCES})
        elif self.path == "/prompts":
            self._send_json(200, {"prompts": FALLBACK_PROMPTS})
        else:
            self._send_json(404, {"error": "not found"})

    def do_POST(self):
        if not self._check_auth():
            return
        length = int(self.headers.get("Content-Length", "0"))
        body = json.loads(self.rfile.read(length).decode("utf-8"))

        if self.path == "/call":
            name = body.get("name")
            args = body.get("arguments", {})
            MockBridgeHandler.last_calls.append((name, args))

            if name == "arcgis_catalog_items":
                self._send_json(
                    200,
                    {
                        "content": [
                            {
                                "type": "text",
                                "text": json.dumps(
                                    {
                                        "project": "Kota_Pintar",
                                        "defaultGdb": r"C:\Projects\Kota_Pintar\Default.gdb",
                                        "layers": [{"mention": "@layer/Jalan", "name": "Jalan", "path": r"C:\Projects\Kota_Pintar\Default.gdb\Jalan"}],
                                        "databases": [{"mention": "@gdb/Default.gdb", "name": "Default.gdb", "path": r"C:\Projects\Kota_Pintar\Default.gdb", "featureClasses": ["Persil", "Jalan"]}],
                                        "folders": [{"mention": "@folder/Data", "alias": "Data", "path": r"C:\DataGIS"}],
                                        "notebooksAndScripts": [],
                                    }
                                ),
                            }
                        ],
                        "isError": False,
                    },
                )
            elif name == "arcgis_capture_view_screenshot" and args.get("return_base64", True):
                self._send_json(
                    200,
                    {
                        "content": [
                            {"type": "text", "text": "Captured View"},
                            {"type": "image", "data": "iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB", "mimeType": "image/png"},
                        ],
                        "isError": False,
                    },
                )
            else:
                self._send_json(
                    200,
                    {
                        "content": [{"type": "text", "text": json.dumps({"tool": name, "args": args})}],
                        "isError": False,
                    },
                )
        elif self.path == "/resources/read":
            uri = body.get("uri")
            self._send_json(
                200,
                {"contents": [{"uri": uri, "mimeType": "application/json", "text": json.dumps({"liveResource": uri})}]},
            )
        else:
            self._send_json(404, {"error": "not found"})

    def _send_json(self, code, payload):
        raw = json.dumps(payload).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)


class TestMcpV3Suite(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        MockBridgeHandler.expected_token = ""
        cls.server = ThreadingHTTPServer(("127.0.0.1", 0), MockBridgeHandler)
        cls.port = cls.server.server_address[1]
        cls.thread = threading.Thread(target=cls.server.serve_forever, daemon=True)
        cls.thread.start()

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()

    def _run_stdio(self, messages, bridge_url=None, profile="compact", extra_env=None):
        env = os.environ.copy()
        env["ARCGIS_MCP_URL"] = bridge_url or f"http://127.0.0.1:{self.port}"
        env["ARCGIS_MCP_PROFILE"] = profile
        env.pop("ARCGIS_MCP_TOKEN", None)
        if extra_env:
            env.update(extra_env)

        proc = subprocess.Popen(
            [sys.executable, str(REPO_ROOT / "mcp_bridge" / "server.py")],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            env=env,
        )
        payload = "\n".join(json.dumps(m) for m in messages) + "\n"
        out, err = proc.communicate(payload, timeout=25)
        self.assertEqual(proc.returncode, 0, msg=f"stderr: {err}")
        return [json.loads(line) for line in out.strip().splitlines() if line.strip()]

    def test_compact_mode_saves_over_80_percent_tokens(self):
        compact_resp = self._run_stdio([{"jsonrpc": "2.0", "id": 1, "method": "tools/list"}], profile="compact")[0]
        full_resp = self._run_stdio([{"jsonrpc": "2.0", "id": 1, "method": "tools/list"}], profile="full")[0]

        compact_tools = compact_resp["result"]["tools"]
        full_tools = full_resp["result"]["tools"]
        self.assertEqual(len(compact_tools), 6)
        self.assertEqual(len(full_tools), 42)

        compact_bytes = len(json.dumps(compact_tools, separators=(",", ":")))
        full_bytes = len(json.dumps(full_tools, separators=(",", ":")))
        savings_ratio = 1.0 - (compact_bytes / full_bytes)
        self.assertGreaterEqual(
            savings_ratio,
            0.80,
            f"Expected >=80% schema token savings, got {savings_ratio:.1%} ({compact_bytes} vs {full_bytes} bytes)",
        )

    def test_headless_geopandas_buffer_kriging_and_terrain_with_at_mentions(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp_dir = Path(tmp)
            gpkg_path = tmp_dir / "kota.gpkg"

            # Create sample rain gauge stations in WGS84 (EPSG:4326)
            gdf = gpd.GeoDataFrame(
                {
                    "stasiun": ["S1", "S2", "S3", "S4", "S5"],
                    "curah_hujan": [120.0, 185.0, 240.0, 160.0, 310.0],
                },
                geometry=[
                    Point(110.35, -7.80),
                    Point(110.40, -7.80),
                    Point(110.38, -7.75),
                    Point(110.33, -7.74),
                    Point(110.42, -7.76),
                ],
                crs="EPSG:4326",
            )
            gdf.to_file(gpkg_path, layer="stasiun_hujan", driver="GPKG")

            # Run 100% HEADLESS against offline bridge port!
            msgs = [
                # 1. Catalog search should discover kota.gpkg AND its inner SQLite layer stasiun_hujan!
                {
                    "jsonrpc": "2.0",
                    "id": 1,
                    "method": "tools/call",
                    "params": {"name": "arcgis_catalog", "arguments": {"op": "search", "target": "stasiun"}},
                },
                # 2. Slash command metric buffer using @db/kota.gpkg/stasiun_hujan -> @out/buffer1km.gpkg
                {
                    "jsonrpc": "2.0",
                    "id": 2,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_slash",
                        "arguments": {"command": "/buffer @db/kota.gpkg/stasiun_hujan 1000 @out/buffer1km.gpkg"},
                    },
                },
                # 3. Headless Ordinary Kriging Geostatistics (normally requires GeoStats license in Pro!)
                {
                    "jsonrpc": "2.0",
                    "id": 3,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_headless",
                        "arguments": {
                            "op": "kriging",
                            "input_path": "@db/kota.gpkg/stasiun_hujan",
                            "output_path": str(tmp_dir / "rain_kriging.asc"),
                            "params": {"value_field": "curah_hujan", "grid_size": 20},
                        },
                    },
                },
                # 4. Headless 3D Terrain Slope + Viewshed on the Kriging grid (normally requires 3D/Spatial Analyst!)
                {
                    "jsonrpc": "2.0",
                    "id": 4,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_headless",
                        "arguments": {
                            "op": "terrain",
                            "input_path": str(tmp_dir / "rain_kriging.asc"),
                            "output_path": str(tmp_dir / "slope.asc"),
                            "params": {"derivative": "slope"},
                        },
                    },
                },
                {
                    "jsonrpc": "2.0",
                    "id": 5,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_headless",
                        "arguments": {
                            "op": "viewshed",
                            "input_path": str(tmp_dir / "rain_kriging.asc"),
                            "output_path": str(tmp_dir / "viewshed.asc"),
                            "params": {"observer_height": 5.0},
                        },
                    },
                },
            ]

            resps = self._run_stdio(
                msgs,
                bridge_url="http://127.0.0.1:59998",  # Pro UI completely offline!
                extra_env={"ARCGIS_DATA_DIRS": str(tmp_dir)},
            )

            # Verify catalog discovery
            cat_data = json.loads(resps[0]["result"]["content"][0]["text"])
            self.assertGreaterEqual(cat_data["localCount"], 1)

            # Verify slash buffer
            buf_data = json.loads(resps[1]["result"]["content"][0]["text"])
            self.assertEqual(buf_data["engine"], "opensource")
            self.assertEqual(buf_data["outputCount"], 5)
            self.assertTrue(Path(buf_data["outputPath"]).is_file())

            # Verify Ordinary Kriging
            krig_data = json.loads(resps[2]["result"]["content"][0]["text"])
            self.assertEqual(krig_data["op"], "kriging")
            self.assertTrue((tmp_dir / "rain_kriging.asc").is_file())
            self.assertGreater(krig_data["maxPredicted"], krig_data["minPredicted"])

            # Verify Slope & Viewshed
            slope_data = json.loads(resps[3]["result"]["content"][0]["text"])
            self.assertEqual(slope_data["op"], "terrain.slope")
            self.assertTrue((tmp_dir / "slope.asc").is_file())

            vs_data = json.loads(resps[4]["result"]["content"][0]["text"])
            self.assertEqual(vs_data["op"], "viewshed")
            self.assertGreater(vs_data["visibleCells"], 0)

    def test_arcgis_notebook_and_script_studio(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp_dir = Path(tmp)
            nb_file = tmp_dir / "analisis_spasial.ipynb"
            py_file = tmp_dir / "hitung_luas.py"

            msgs = [
                # 1. Create ArcGIS Notebook with initial code cell
                {
                    "jsonrpc": "2.0",
                    "id": 1,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_notebook",
                        "arguments": {
                            "op": "create",
                            "path": str(nb_file),
                            "params": {"title": "Analisis Banjir"},
                            "code": "x = 21\nprint('tahap 1 siap')",
                        },
                    },
                },
                # 2. Append a second code cell using variable from cell 1
                {
                    "jsonrpc": "2.0",
                    "id": 2,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_notebook",
                        "arguments": {
                            "op": "append_cell",
                            "path": "@notebook/analisis_spasial.ipynb",
                            "cell_type": "code",
                            "code": "x * 2",
                        },
                    },
                },
                # 3. Execute all cells headlessly and persist outputs inside .ipynb!
                {
                    "jsonrpc": "2.0",
                    "id": 3,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_notebook",
                        "arguments": {
                            "op": "run_all",
                            "path": "@notebook/analisis_spasial.ipynb",
                            "backend": "opensource",
                        },
                    },
                },
                # 4. Write, patch, and execute a .py script
                {
                    "jsonrpc": "2.0",
                    "id": 4,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_notebook",
                        "arguments": {
                            "op": "write_script",
                            "path": str(py_file),
                            "code": "FACTOR = 10\nresult = {'luas_ha': 5 * FACTOR}\n",
                        },
                    },
                },
                {
                    "jsonrpc": "2.0",
                    "id": 5,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_notebook",
                        "arguments": {
                            "op": "patch_script",
                            "path": "@script/hitung_luas.py",
                            "params": {"target_text": "FACTOR = 10", "replacement_text": "FACTOR = 25"},
                        },
                    },
                },
                {
                    "jsonrpc": "2.0",
                    "id": 6,
                    "method": "tools/call",
                    "params": {
                        "name": "arcgis_notebook",
                        "arguments": {"op": "run_script", "path": "@script/hitung_luas.py"},
                    },
                },
            ]

            resps = self._run_stdio(
                msgs,
                bridge_url=f"http://127.0.0.1:{self.port}",
                extra_env={"ARCGIS_DATA_DIRS": str(tmp_dir)},
            )

            # Verify .ipynb kernel metadata & saved cell outputs on disk!
            saved_nb = json.loads(nb_file.read_text(encoding="utf-8"))
            self.assertEqual(saved_nb["metadata"]["kernelspec"]["name"], "arcgispro-py3")
            self.assertEqual(len(saved_nb["cells"]), 3)  # 1 markdown + 2 code cells
            self.assertIn("tahap 1 siap", "".join(saved_nb["cells"][1]["outputs"][0]["text"]))
            self.assertEqual("".join(saved_nb["cells"][2]["outputs"][0]["data"]["text/plain"]), "42")

            # Verify patched .py execution result
            py_exec = json.loads(resps[5]["result"]["content"][0]["text"])
            self.assertTrue(py_exec["ok"])
            self.assertIn("125", py_exec["result"])

    def test_at_gdb_resolution_quick_layout_and_slash_prompts(self):
        MockBridgeHandler.last_calls.clear()
        msgs = [
            # /add @gdb/Persil -> should resolve against MockBridge's Default.gdb and call arcgis_add_layer!
            {
                "jsonrpc": "2.0",
                "id": 1,
                "method": "tools/call",
                "params": {"name": "arcgis_slash", "arguments": {"command": "/add @gdb/Persil"}},
            },
            # 1-call quick_layout -> should dispatch arcgis_batch_execute with neatline, map_frame, legend, etc.
            {
                "jsonrpc": "2.0",
                "id": 2,
                "method": "tools/call",
                "params": {
                    "name": "arcgis_layout",
                    "arguments": {
                        "op": "quick_layout",
                        "layout_name": "Peta_Admin",
                        "paper_size": "A3",
                        "orientation": "LANDSCAPE",
                        "title": "PETA ADMINISTRASI KOTA",
                        "output_path": r"C:\Temp\peta_admin.pdf",
                    },
                },
            },
            {"jsonrpc": "2.0", "id": 3, "method": "resources/templates/list"},
            {"jsonrpc": "2.0", "id": 4, "method": "prompts/list"},
        ]

        resps = self._run_stdio(msgs)
        self.assertFalse(resps[0]["result"]["isError"])

        # Verify @gdb/Persil resolved to C:\Projects\Kota_Pintar\Default.gdb\Persil
        add_calls = [c for c in MockBridgeHandler.last_calls if c[0] == "arcgis_add_layer"]
        self.assertEqual(len(add_calls), 1)
        self.assertTrue(add_calls[0][1]["source_path"].endswith(r"Default.gdb\Persil"))

        # Verify 1-call quick_layout batched 9 steps (create + elements + export)
        batch_calls = [c for c in MockBridgeHandler.last_calls if c[0] == "arcgis_batch_execute"]
        self.assertEqual(len(batch_calls), 1)
        self.assertEqual(len(batch_calls[0][1]["steps"]), 9)

        # Verify resource templates & slash prompts
        self.assertEqual(len(resps[2]["result"]["resourceTemplates"]), 2)
        prompt_names = {p["name"] for p in resps[3]["result"]["prompts"]}
        self.assertTrue({"add", "catalog", "headless", "notebook", "layout"}.issubset(prompt_names))


class TestSchemaParityAndConfigs(unittest.TestCase):
    def test_csharp_and_python_42_tool_catalogs_match_exactly(self):
        py_names = [t["name"] for t in FALLBACK_TOOLS]
        self.assertEqual(len(py_names), 42)
        self.assertEqual(len(py_names), len(set(py_names)))

        cs_dir = REPO_ROOT / "ArcGISProMcpAddIn" / "Bridge"
        pattern = re.compile(r'new(?: ToolDescriptor)?\(\s*"(arcgis_[a-z0-9_]+)"')
        cs_names = set()
        for cs_file in cs_dir.rglob("*.cs"):
            for match in pattern.finditer(cs_file.read_text(encoding="utf-8")):
                cs_names.add(match.group(1))

        self.assertEqual(set(py_names), cs_names)

    def test_merge_preserves_existing_servers_and_sets_compact_profile(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            vs_path = tmp_path / "mcp.json"
            vs_path.write_text(json.dumps({"servers": {"other": {"type": "stdio", "command": "node"}}}), encoding="utf-8")
            configure_clients.merge_config(vs_path, "vscode", "python", 50550, dry_run=False)
            vs_data = json.loads(vs_path.read_text(encoding="utf-8"))
            self.assertIn("other", vs_data["servers"])
            self.assertEqual(vs_data["servers"]["arcgis_pro"]["env"]["ARCGIS_MCP_PROFILE"], "compact")


if __name__ == "__main__":
    unittest.main()
