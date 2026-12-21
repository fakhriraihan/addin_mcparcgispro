using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ArcGIS.Desktop.Core.Geoprocessing;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class GeoprocessingAndArcPyModule : IToolModule
    {
        public string Category => "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy";

        private static readonly object PytLock = new();
        private const string RuntimePytVersion = "2.0.0";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_run_geoprocessing", "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
                "Execute ANY ArcGIS Pro Geoprocessing tool across all installed toolboxes (Analysis 'analysis.*', Data Management 'management.*', 3D Analyst '3d.*', Spatial Analyst 'sa.*', Geostatistical Analyst 'ga.*', Image Analyst 'ia.*', Network Analyst 'na.*', Cartography 'cartography.*', Conversion 'conversion.*', Space Time 'stpm.*', or custom .tbx/.atbx/.pyt paths) with full environment settings.",
                new Dictionary<string, object>
                {
                    ["tool_name"] = Prop("string", "Toolbox-qualified tool name (e.g. 'analysis.Buffer', '3d.Viewshed', 'sa.Slope', 'ga.EmpiricalBayesianKriging', 'management.Project') or full tool path."),
                    ["parameters"] = ArrayProp("Ordered array of tool parameter values. Sub-arrays are joined with ';' as ArcGIS GP multivalues."),
                    ["environments"] = ObjectProp("Optional GP environments dictionary, e.g. {'overwriteOutput': 'true', 'workspace': 'C:\\\\proj\\\\Default.gdb', 'outputCoordinateSystem': 'EPSG:32748', 'cellSize': '10', 'mask': 'StudyArea'}."),
                    ["add_outputs_to_map"] = Prop("boolean", "Automatically add resulting datasets to the active Map/Scene (default true).")
                }, new[] { "tool_name", "parameters" }),

            new("arcgis_search_gp_tools", "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
                "Search all installed ArcGIS Pro Geoprocessing toolboxes and tools by keyword or wildcard (e.g. 'kriging', 'viewshed', 'watershed', 'cluster', 'tin', 'network').",
                new Dictionary<string, object>
                {
                    ["keyword"] = Prop("string", "Search keyword (case-insensitive substring match across tool names and toolbox aliases)."),
                    ["toolbox_alias"] = Prop("string", "Optional toolbox alias filter, e.g. 'analysis', '3d', 'sa', 'ga', 'management', 'cartography', 'na'."),
                    ["limit"] = Prop("integer", "Maximum tools to return (default 60).")
                }, new[] { "keyword" }),

            new("arcgis_inspect_gp_tool", "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
                "Inspect the exact parameter signature, data types, required/optional flags, allowed filter values, and arcpy.Usage() syntax of any ArcGIS Pro Geoprocessing tool before calling arcgis_run_geoprocessing.",
                new Dictionary<string, object>
                {
                    ["tool_name"] = Prop("string", "Tool name to inspect, e.g. 'analysis.Buffer', 'ga.EmpiricalBayesianKriging', '3d.Viewshed', or 'Buffer_analysis'.")
                }, new[] { "tool_name" }),

            new("arcgis_execute_arcpy", "Geoprocessing, 3D/Spatial/Geostatistics & ArcPy",
                "Execute custom Python / ArcPy code! In 'in_process' mode (default), runs inside ArcGIS Pro's live session so `arcpy.mp.ArcGISProject('CURRENT')` directly manipulates open maps, layers, tables, charts, symbology, and layouts, alongside `arcpy.sa` (Raster Algebra), `arcpy.ga` (Geostatistics), `arcpy.ddd` (3D), `arcpy.na`, `numpy`, and `pandas`. Assign any JSON-serializable value to `result` or print to stdout.",
                new Dictionary<string, object>
                {
                    ["python_code"] = Prop("string", "Python / ArcPy code to execute. You may assign `result = {...}` to return structured JSON alongside captured stdout."),
                    ["mode"] = EnumProp("Execution mode: 'in_process' runs inside live ArcGIS Pro (`ArcGISProject('CURRENT')` supported); 'external_propy' runs in an isolated propy.bat child process.", "in_process", "external_propy"),
                    ["timeout_seconds"] = Prop("integer", "Timeout in seconds for external_propy mode (default 300).")
                }, new[] { "python_code" })
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_run_geoprocessing" => RunGeoprocessingAsync(args),
                "arcgis_search_gp_tools" => SearchGpToolsAsync(args),
                "arcgis_inspect_gp_tool" => InspectGpToolAsync(args),
                "arcgis_execute_arcpy" => ExecuteArcPyAsync(args),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static async Task<JsonObject> RunGeoprocessingAsync(JsonObject args)
        {
            var toolName = RequireString(args, "tool_name");
            var paramArray = args["parameters"] as JsonArray ?? new JsonArray();
            var addToMap = GetBool(args, "add_outputs_to_map", defaultValue: true);

            var formattedParams = paramArray.Select(FormatGpParameter).ToArray();
            var gpValues = Geoprocessing.MakeValueArray(formattedParams);

            var envList = new List<KeyValuePair<string, string>>
            {
                new("overwriteOutput", "true")
            };

            if (args["environments"] is JsonObject envObj)
            {
                foreach (var kv in envObj)
                {
                    if (kv.Value == null) continue;
                    envList.RemoveAll(e => string.Equals(e.Key, kv.Key, StringComparison.OrdinalIgnoreCase));
                    envList.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.ToString()));
                }
            }

            var flags = GPExecuteToolFlags.RefreshProjectItems;
            if (addToMap)
                flags |= GPExecuteToolFlags.AddOutputsToMap;

            var gpResult = await Geoprocessing.ExecuteToolAsync(
                toolName,
                gpValues,
                envList,
                CancellationToken.None,
                null,
                flags).ConfigureAwait(false);

            var messages = gpResult.Messages?
                .Select(m => new { type = m.Type.ToString(), code = m.ErrorCode, text = m.Text })
                .ToList();

            return JsonResult(new
            {
                tool = toolName,
                isFailed = gpResult.IsFailed,
                isCanceled = gpResult.IsCanceled,
                returnValue = gpResult.ReturnValue,
                values = gpResult.Values?.ToList(),
                messages
            }, isError: gpResult.IsFailed);
        }

        private static async Task<JsonObject> SearchGpToolsAsync(JsonObject args)
        {
            var keyword = RequireString(args, "keyword");
            var alias = GetString(args, "toolbox_alias") ?? "";
            var limit = Math.Clamp(GetInt(args, "limit") ?? 60, 1, 500);

            var pytPath = EnsureRuntimePyt();
            var outJsonPath = CreateTempFilePath(".json");

            try
            {
                var gpValues = Geoprocessing.MakeValueArray(keyword, alias, limit.ToString(), outJsonPath);
                var gpRes = await Geoprocessing.ExecuteToolAsync(
                    Path.Combine(pytPath, "SearchTools"),
                    gpValues,
                    null,
                    CancellationToken.None,
                    null,
                    GPExecuteToolFlags.None).ConfigureAwait(false);

                if (File.Exists(outJsonPath))
                    return TextResult(await File.ReadAllTextAsync(outJsonPath).ConfigureAwait(false), isError: gpRes.IsFailed);

                var errMsgs = string.Join("\n", gpRes.Messages?.Select(m => m.Text) ?? Array.Empty<string>());
                return TextResult($"Failed to search GP tools: {errMsgs}", isError: true);
            }
            finally
            {
                TryDeleteFile(outJsonPath);
            }
        }

        private static async Task<JsonObject> InspectGpToolAsync(JsonObject args)
        {
            var toolName = RequireString(args, "tool_name");
            var pytPath = EnsureRuntimePyt();
            var outJsonPath = CreateTempFilePath(".json");

            try
            {
                var gpValues = Geoprocessing.MakeValueArray(toolName, outJsonPath);
                var gpRes = await Geoprocessing.ExecuteToolAsync(
                    Path.Combine(pytPath, "InspectTool"),
                    gpValues,
                    null,
                    CancellationToken.None,
                    null,
                    GPExecuteToolFlags.None).ConfigureAwait(false);

                if (File.Exists(outJsonPath))
                    return TextResult(await File.ReadAllTextAsync(outJsonPath).ConfigureAwait(false), isError: gpRes.IsFailed);

                var errMsgs = string.Join("\n", gpRes.Messages?.Select(m => m.Text) ?? Array.Empty<string>());
                return TextResult($"Failed to inspect GP tool '{toolName}': {errMsgs}", isError: true);
            }
            finally
            {
                TryDeleteFile(outJsonPath);
            }
        }

        private static async Task<JsonObject> ExecuteArcPyAsync(JsonObject args)
        {
            if (!Module1.Current.Bridge.AllowArcPyExecution)
            {
                return TextResult(
                    "ArcPy code execution is currently disabled. Enable 'Allow ArcPy Execution' in the ArcGIS Pro MCP Bridge Dockpane (or set ARCGIS_MCP_ALLOW_ARCPY=true).",
                    isError: true);
            }

            var code = RequireString(args, "python_code");
            var mode = (GetString(args, "mode") ?? "in_process").ToLowerInvariant();
            var timeoutSec = Math.Clamp(GetInt(args, "timeout_seconds") ?? 300, 5, 3600);

            if (mode == "external_propy")
                return await RunExternalProPyAsync(code, timeoutSec).ConfigureAwait(false);

            var pytPath = EnsureRuntimePyt();
            var scriptPath = CreateTempFilePath(".py");
            var outJsonPath = CreateTempFilePath(".json");

            try
            {
                await File.WriteAllTextAsync(scriptPath, code, Encoding.UTF8).ConfigureAwait(false);

                var gpValues = Geoprocessing.MakeValueArray(scriptPath, outJsonPath);
                var gpRes = await Geoprocessing.ExecuteToolAsync(
                    Path.Combine(pytPath, "ExecuteArcPy"),
                    gpValues,
                    null,
                    CancellationToken.None,
                    null,
                    GPExecuteToolFlags.RefreshProjectItems).ConfigureAwait(false);

                if (File.Exists(outJsonPath))
                {
                    var raw = await File.ReadAllTextAsync(outJsonPath, Encoding.UTF8).ConfigureAwait(false);
                    var parsed = JsonNode.Parse(raw)?.AsObject();
                    var ok = parsed?["success"]?.GetValue<bool>() ?? !gpRes.IsFailed;
                    return TextResult(raw, isError: !ok);
                }

                var gpMsgs = string.Join("\n", gpRes.Messages?.Select(m => $"[{m.Type}] {m.Text}") ?? Array.Empty<string>());
                return TextResult($"ArcPy execution finished without output JSON.\nGP Messages:\n{gpMsgs}", isError: gpRes.IsFailed);
            }
            finally
            {
                TryDeleteFile(scriptPath);
                TryDeleteFile(outJsonPath);
            }
        }

        private static async Task<JsonObject> RunExternalProPyAsync(string userCode, int timeoutSec)
        {
            var proBinDir = Path.GetDirectoryName(typeof(ArcGIS.Desktop.Framework.FrameworkApplication).Assembly.Location)
                            ?? @"C:\Program Files\ArcGIS\Pro\bin";
            var proPyBat = Path.Combine(proBinDir, "Python", "scripts", "propy.bat");
            if (!File.Exists(proPyBat))
                throw new FileNotFoundException($"propy.bat not found at '{proPyBat}'. Use mode='in_process' instead.");

            var userScriptPath = CreateTempFilePath(".py");
            var wrapperPath = CreateTempFilePath("_runner.py");
            var outJsonPath = CreateTempFilePath(".json");

            var wrapperCode = """
                import io, json, sys, traceback

                script_path, out_path = sys.argv[1], sys.argv[2]
                stdout_buf, stderr_buf = io.StringIO(), io.StringIO()
                old_out, old_err = sys.stdout, sys.stderr
                sys.stdout, sys.stderr = stdout_buf, stderr_buf
                payload = {"mode": "external_propy", "success": True, "result": None, "stdout": "", "stderr": "", "error": None}
                try:
                    import arcpy
                    ns = {"__name__": "__main__", "arcpy": arcpy}
                    with open(script_path, "r", encoding="utf-8") as f:
                        code = f.read()
                    exec(compile(code, script_path, "exec"), ns, ns)
                    if "result" in ns:
                        try:
                            json.dumps(ns["result"])
                            payload["result"] = ns["result"]
                        except TypeError:
                            payload["result"] = str(ns["result"])
                except Exception:
                    payload["success"] = False
                    payload["error"] = traceback.format_exc()
                finally:
                    sys.stdout, sys.stderr = old_out, old_err
                    payload["stdout"] = stdout_buf.getvalue()
                    payload["stderr"] = stderr_buf.getvalue()
                    with open(out_path, "w", encoding="utf-8") as out_f:
                        json.dump(payload, out_f, indent=2)
                """;

            try
            {
                await File.WriteAllTextAsync(userScriptPath, userCode, Encoding.UTF8).ConfigureAwait(false);
                await File.WriteAllTextAsync(wrapperPath, wrapperCode, Encoding.UTF8).ConfigureAwait(false);

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"\"{proPyBat}\" \"{wrapperPath}\" \"{userScriptPath}\" \"{outJsonPath}\"\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start propy.bat.");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
                try
                {
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return TextResult($"External propy.bat timed out after {timeoutSec} seconds.", isError: true);
                }

                if (File.Exists(outJsonPath))
                {
                    var raw = await File.ReadAllTextAsync(outJsonPath, Encoding.UTF8).ConfigureAwait(false);
                    var ok = JsonNode.Parse(raw)?["success"]?.GetValue<bool>() ?? (proc.ExitCode == 0);
                    return TextResult(raw, isError: !ok);
                }

                var stdErr = await proc.StandardError.ReadToEndAsync().ConfigureAwait(false);
                return TextResult($"External propy.bat exited with code {proc.ExitCode}: {stdErr}", isError: true);
            }
            finally
            {
                TryDeleteFile(userScriptPath);
                TryDeleteFile(wrapperPath);
                TryDeleteFile(outJsonPath);
            }
        }

        private static object FormatGpParameter(JsonNode? node)
        {
            if (node == null) return "";
            if (node is JsonArray arr)
                return string.Join(";", arr.Select(x => x?.ToString() ?? ""));
            if (node is JsonValue jv && jv.TryGetValue<string>(out var s))
                return s;
            return node.ToString();
        }

        private static string CreateTempFilePath(string suffix)
        {
            var dir = Path.Combine(Path.GetTempPath(), "ArcGISProMcpTemp");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"mcp_{Guid.NewGuid():N}{suffix}");
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string EnsureRuntimePyt()
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ArcGISProMcpAddIn");
            Directory.CreateDirectory(dir);

            var pytPath = Path.Combine(dir, "ArcGisMcpRuntime.pyt");
            var verPath = Path.Combine(dir, "ArcGisMcpRuntime.version");

            lock (PytLock)
            {
                var currentVer = File.Exists(verPath) ? File.ReadAllText(verPath).Trim() : "";
                if (!File.Exists(pytPath) || currentVer != RuntimePytVersion)
                {
                    File.WriteAllText(pytPath, GetRuntimePytSource(), Encoding.UTF8);
                    File.WriteAllText(verPath, RuntimePytVersion, Encoding.UTF8);
                }
            }

            return pytPath;
        }

        private static string GetRuntimePytSource()
        {
            return """
                # -*- coding: utf-8 -*-
                import io
                import json
                import sys
                import traceback
                import arcpy


                class Toolbox(object):
                    def __init__(self):
                        self.label = "ArcGIS MCP Runtime Toolbox"
                        self.alias = "arcgismcpruntime"
                        self.tools = [SearchTools, InspectTool, ExecuteArcPy]


                class SearchTools(object):
                    def __init__(self):
                        self.label = "Search GP Tools"
                        self.canRunInBackground = False

                    def getParameterInfo(self):
                        return [
                            arcpy.Parameter(name="keyword", displayName="Keyword", datatype="GPString", parameterType="Required", direction="Input"),
                            arcpy.Parameter(name="toolbox_alias", displayName="Toolbox Alias", datatype="GPString", parameterType="Optional", direction="Input"),
                            arcpy.Parameter(name="limit", displayName="Limit", datatype="GPLong", parameterType="Required", direction="Input"),
                            arcpy.Parameter(name="out_json", displayName="Output JSON", datatype="GPString", parameterType="Required", direction="Input"),
                        ]

                    def execute(self, parameters, messages):
                        kw = (parameters[0].valueAsText or "").lower()
                        tb_filter = (parameters[1].valueAsText or "").lower()
                        limit = int(parameters[2].value or 60)
                        out_json = parameters[3].valueAsText

                        matches = []
                        all_tools = arcpy.ListTools("*") or []
                        for t in all_tools:
                            # arcpy.ListTools returns 'ToolName_alias'
                            if "_" in t:
                                name_part, alias_part = t.rsplit("_", 1)
                            else:
                                name_part, alias_part = t, ""
                            if tb_filter and alias_part.lower() != tb_filter:
                                continue
                            canonical = f"{alias_part}.{name_part}" if alias_part else name_part
                            if kw in t.lower() or kw in canonical.lower():
                                usage_line = ""
                                try:
                                    usage_line = (arcpy.Usage(t) or "").splitlines()[0]
                                except Exception:
                                    pass
                                matches.append({
                                    "toolName": canonical,
                                    "legacyName": t,
                                    "toolboxAlias": alias_part,
                                    "usage": usage_line,
                                })
                                if len(matches) >= limit:
                                    break

                        with open(out_json, "w", encoding="utf-8") as f:
                            json.dump({"keyword": kw, "toolboxFilter": tb_filter, "returned": len(matches), "tools": matches}, f, indent=2)


                class InspectTool(object):
                    def __init__(self):
                        self.label = "Inspect GP Tool"
                        self.canRunInBackground = False

                    def getParameterInfo(self):
                        return [
                            arcpy.Parameter(name="tool_name", displayName="Tool Name", datatype="GPString", parameterType="Required", direction="Input"),
                            arcpy.Parameter(name="out_json", displayName="Output JSON", datatype="GPString", parameterType="Required", direction="Input"),
                        ]

                    def execute(self, parameters, messages):
                        raw_name = parameters[0].valueAsText or ""
                        out_json = parameters[1].valueAsText

                        candidates = [raw_name]
                        if "." in raw_name:
                            alias, tname = raw_name.split(".", 1)
                            candidates.append(f"{tname}_{alias}")

                        chosen = raw_name
                        usage = ""
                        param_infos = []
                        err = None

                        for cand in candidates:
                            try:
                                u = arcpy.Usage(cand)
                                if u and not u.lower().startswith("tool ") and "not valid" not in u.lower():
                                    chosen = cand
                                    usage = u
                                    for idx, p in enumerate(arcpy.GetParameterInfo(cand) or []):
                                        flt = None
                                        try:
                                            if p.filter and p.filter.list:
                                                flt = list(p.filter.list)
                                        except Exception:
                                            pass
                                        param_infos.append({
                                            "index": idx,
                                            "name": getattr(p, "name", ""),
                                            "displayName": getattr(p, "displayName", ""),
                                            "datatype": str(getattr(p, "datatype", "")),
                                            "parameterType": getattr(p, "parameterType", ""),
                                            "direction": getattr(p, "direction", ""),
                                            "category": getattr(p, "category", ""),
                                            "defaultValue": getattr(p, "valueAsText", None),
                                            "allowedValues": flt,
                                        })
                                    break
                            except Exception as exc:
                                err = str(exc)

                        payload = {
                            "requestedTool": raw_name,
                            "resolvedTool": chosen,
                            "usage": usage,
                            "parameterCount": len(param_infos),
                            "parameters": param_infos,
                            "error": None if usage or param_infos else (err or f"Tool '{raw_name}' not found or unlicensed."),
                        }
                        with open(out_json, "w", encoding="utf-8") as f:
                            json.dump(payload, f, indent=2)


                class ExecuteArcPy(object):
                    def __init__(self):
                        self.label = "Execute In-Process ArcPy"
                        self.canRunInBackground = False

                    def getParameterInfo(self):
                        return [
                            arcpy.Parameter(name="script_path", displayName="Script Path", datatype="GPString", parameterType="Required", direction="Input"),
                            arcpy.Parameter(name="out_json", displayName="Output JSON", datatype="GPString", parameterType="Required", direction="Input"),
                        ]

                    def execute(self, parameters, messages):
                        script_path = parameters[0].valueAsText
                        out_json = parameters[1].valueAsText

                        stdout_buf = io.StringIO()
                        stderr_buf = io.StringIO()
                        old_out, old_err = sys.stdout, sys.stderr
                        sys.stdout, sys.stderr = stdout_buf, stderr_buf

                        payload = {
                            "mode": "in_process",
                            "success": True,
                            "result": None,
                            "stdout": "",
                            "stderr": "",
                            "error": None,
                        }

                        try:
                            aprx = None
                            try:
                                aprx = arcpy.mp.ArcGISProject("CURRENT")
                            except Exception:
                                pass
                            ns = {"__name__": "__main__", "arcpy": arcpy, "aprx": aprx}
                            with open(script_path, "r", encoding="utf-8") as sf:
                                code = sf.read()
                            exec(compile(code, script_path, "exec"), ns, ns)
                            if "result" in ns:
                                try:
                                    json.dumps(ns["result"])
                                    payload["result"] = ns["result"]
                                except TypeError:
                                    payload["result"] = str(ns["result"])
                        except Exception:
                            payload["success"] = False
                            payload["error"] = traceback.format_exc()
                        finally:
                            sys.stdout, sys.stderr = old_out, old_err
                            payload["stdout"] = stdout_buf.getvalue()
                            payload["stderr"] = stderr_buf.getvalue()
                            with open(out_json, "w", encoding="utf-8") as out_f:
                                json.dump(payload, out_f, indent=2)
                """;
        }
    }
}
