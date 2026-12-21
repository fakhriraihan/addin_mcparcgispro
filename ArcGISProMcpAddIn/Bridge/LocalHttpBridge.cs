using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace ArcGISProMcpAddIn.Bridge
{
    internal sealed class LocalHttpBridge
    {
        private readonly int _port;
        private readonly string? _expectedToken;
        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private bool _allowArcPyExecution;

        public LocalHttpBridge(int port = 50550)
        {
            _port = port;
            _expectedToken = Environment.GetEnvironmentVariable("ARCGIS_MCP_TOKEN");
            var allowEnv = Environment.GetEnvironmentVariable("ARCGIS_MCP_ALLOW_ARCPY");
            _allowArcPyExecution = string.IsNullOrWhiteSpace(allowEnv) || !string.Equals(allowEnv, "false", StringComparison.OrdinalIgnoreCase);
        }

        public int Port => _port;
        public bool IsRunning => _listener?.IsListening == true;

        public bool AllowArcPyExecution
        {
            get => _allowArcPyExecution;
            set
            {
                if (_allowArcPyExecution == value) return;
                _allowArcPyExecution = value;
                Log($"ArcPy script execution {(value ? "ENABLED" : "DISABLED")}.");
                StatusChanged?.Invoke();
            }
        }

        public event Action<string>? LogMessage;
        public event Action? StatusChanged;

        public void Start()
        {
            if (IsRunning) return;

            _cts = new CancellationTokenSource();
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Start();

            Log($"MCP Bridge v2.0 started on http://127.0.0.1:{_port}/ ({ArcGisToolsHandler.ToolCount} tools registered)");
            StatusChanged?.Invoke();

            _ = Task.Run(() => ListenLoopAsync(_cts.Token));
        }

        public void Stop()
        {
            try
            {
                _cts?.Cancel();
                _listener?.Stop();
                _listener?.Close();
            }
            catch (Exception ex)
            {
                Log($"Error stopping bridge: {ex.Message}");
            }
            finally
            {
                _listener = null;
                Log("MCP Bridge stopped.");
                StatusChanged?.Invoke();
            }
        }

        private async Task ListenLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
            {
                try
                {
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => HandleRequestAsync(context), ct);
                }
                catch (HttpListenerException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log($"Listener error: {ex.Message}");
                }
            }
        }

        private bool IsAuthorized(HttpListenerRequest req)
        {
            if (string.IsNullOrWhiteSpace(_expectedToken))
                return true;

            var header = req.Headers["X-MCP-Token"];
            if (string.Equals(header, _expectedToken, StringComparison.Ordinal))
                return true;

            var auth = req.Headers["Authorization"];
            if (!string.IsNullOrEmpty(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                var token = auth.Substring("Bearer ".Length).Trim();
                return string.Equals(token, _expectedToken, StringComparison.Ordinal);
            }
            return false;
        }

        private async Task HandleRequestAsync(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            res.ContentType = "application/json; charset=utf-8";

            try
            {
                if (!IsAuthorized(req))
                {
                    await WriteJsonAsync(res, 401, new { error = "Unauthorized. Check ARCGIS_MCP_TOKEN." }).ConfigureAwait(false);
                    return;
                }

                var path = req.Url?.AbsolutePath?.TrimEnd('/') ?? "";
                if (string.IsNullOrEmpty(path)) path = "/";

                if (req.HttpMethod == "GET" && path == "/health")
                {
                    await WriteJsonAsync(res, 200, new
                    {
                        status = "ok",
                        service = "ArcGISProMcpAddIn",
                        version = "2.0.0",
                        port = _port,
                        toolCount = ArcGisToolsHandler.ToolCount,
                        allowArcPy = _allowArcPyExecution
                    }).ConfigureAwait(false);
                    return;
                }

                if (req.HttpMethod == "GET" && path == "/tools")
                {
                    var tools = ArcGisToolsHandler.GetToolDefinitions();
                    await WriteRawJsonAsync(res, 200, JsonSerializer.Serialize(new { tools })).ConfigureAwait(false);
                    return;
                }

                if (req.HttpMethod == "POST" && path == "/call")
                {
                    var payload = await ReadJsonBodyAsync(req).ConfigureAwait(false);
                    var toolName = payload["name"]?.GetValue<string>()
                                   ?? throw new ArgumentException("Missing 'name' field.");
                    var args = payload["arguments"] as JsonObject ?? new JsonObject();

                    Log($"TOOL -> {toolName}");
                    var result = await ArcGisToolsHandler.ExecuteToolAsync(toolName, args).ConfigureAwait(false);
                    await WriteRawJsonAsync(res, 200, result.ToJsonString()).ConfigureAwait(false);
                    return;
                }

                if (req.HttpMethod == "GET" && path == "/resources")
                {
                    var resources = ArcGisToolsHandler.GetResourceDefinitions();
                    await WriteRawJsonAsync(res, 200, JsonSerializer.Serialize(new { resources })).ConfigureAwait(false);
                    return;
                }

                if (req.HttpMethod == "POST" && path == "/resources/read")
                {
                    var payload = await ReadJsonBodyAsync(req).ConfigureAwait(false);
                    var uri = payload["uri"]?.GetValue<string>()
                              ?? throw new ArgumentException("Missing 'uri' field.");
                    Log($"RESOURCE -> {uri}");
                    var result = await ArcGisToolsHandler.ReadResourceAsync(uri).ConfigureAwait(false);
                    await WriteRawJsonAsync(res, 200, result.ToJsonString()).ConfigureAwait(false);
                    return;
                }

                if (req.HttpMethod == "GET" && path == "/prompts")
                {
                    var prompts = ArcGisToolsHandler.GetPromptDefinitions();
                    await WriteRawJsonAsync(res, 200, JsonSerializer.Serialize(new { prompts })).ConfigureAwait(false);
                    return;
                }

                if (req.HttpMethod == "POST" && path == "/prompts/get")
                {
                    var payload = await ReadJsonBodyAsync(req).ConfigureAwait(false);
                    var name = payload["name"]?.GetValue<string>()
                               ?? throw new ArgumentException("Missing 'name' field.");
                    var args = payload["arguments"] as JsonObject ?? new JsonObject();
                    var result = ArcGisToolsHandler.GetPromptContent(name, args);
                    await WriteRawJsonAsync(res, 200, result.ToJsonString()).ConfigureAwait(false);
                    return;
                }

                if (req.HttpMethod == "POST" && path == "/mcp")
                {
                    var rpc = await ReadJsonBodyAsync(req).ConfigureAwait(false);
                    var id = rpc["id"];
                    var method = rpc["method"]?.GetValue<string>() ?? "";
                    var @params = rpc["params"] as JsonObject ?? new JsonObject();

                    if (id == null)
                    {
                        res.StatusCode = 202;
                        res.Close();
                        return;
                    }

                    Log($"MCP -> {method}");
                    var rpcResponse = await HandleJsonRpcAsync(id, method, @params).ConfigureAwait(false);
                    await WriteRawJsonAsync(res, 200, rpcResponse.ToJsonString()).ConfigureAwait(false);
                    return;
                }

                await WriteJsonAsync(res, 404, new { error = $"Unknown endpoint: {req.HttpMethod} {path}" }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"Request error: {ex.Message}");
                await WriteJsonAsync(res, 500, new { error = ex.Message }).ConfigureAwait(false);
            }
        }

        private static async Task<JsonObject> ReadJsonBodyAsync(HttpListenerRequest req)
        {
            using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync().ConfigureAwait(false);
            return JsonNode.Parse(body)?.AsObject()
                   ?? throw new ArgumentException("Invalid JSON object body.");
        }

        private static async Task<JsonObject> HandleJsonRpcAsync(JsonNode? id, string method, JsonObject @params)
        {
            JsonNode? resultNode;
            switch (method)
            {
                case "initialize":
                    var clientVer = @params["protocolVersion"]?.GetValue<string>() ?? "2024-11-05";
                    resultNode = new JsonObject
                    {
                        ["protocolVersion"] = clientVer,
                        ["capabilities"] = new JsonObject
                        {
                            ["tools"] = new JsonObject { ["listChanged"] = false },
                            ["resources"] = new JsonObject { ["listChanged"] = false },
                            ["prompts"] = new JsonObject { ["listChanged"] = false }
                        },
                        ["serverInfo"] = new JsonObject
                        {
                            ["name"] = "arcgis-pro-mcp",
                            ["version"] = "2.0.0"
                        }
                    };
                    break;

                case "ping":
                    resultNode = new JsonObject();
                    break;

                case "tools/list":
                    resultNode = new JsonObject
                    {
                        ["tools"] = JsonSerializer.SerializeToNode(ArcGisToolsHandler.GetToolDefinitions())
                    };
                    break;

                case "tools/call":
                    var name = @params["name"]?.GetValue<string>() ?? "";
                    var args = @params["arguments"] as JsonObject ?? new JsonObject();
                    resultNode = await ArcGisToolsHandler.ExecuteToolAsync(name, args).ConfigureAwait(false);
                    break;

                case "resources/list":
                    resultNode = new JsonObject
                    {
                        ["resources"] = JsonSerializer.SerializeToNode(ArcGisToolsHandler.GetResourceDefinitions())
                    };
                    break;

                case "resources/read":
                    var uri = @params["uri"]?.GetValue<string>() ?? "";
                    resultNode = await ArcGisToolsHandler.ReadResourceAsync(uri).ConfigureAwait(false);
                    break;

                case "prompts/list":
                    resultNode = new JsonObject
                    {
                        ["prompts"] = JsonSerializer.SerializeToNode(ArcGisToolsHandler.GetPromptDefinitions())
                    };
                    break;

                case "prompts/get":
                    var pName = @params["name"]?.GetValue<string>() ?? "";
                    var pArgs = @params["arguments"] as JsonObject ?? new JsonObject();
                    resultNode = ArcGisToolsHandler.GetPromptContent(pName, pArgs);
                    break;

                default:
                    return new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id?.DeepClone(),
                        ["error"] = new JsonObject
                        {
                            ["code"] = -32601,
                            ["message"] = $"Method not found: {method}"
                        }
                    };
            }

            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id?.DeepClone(),
                ["result"] = resultNode
            };
        }

        private static async Task WriteJsonAsync(HttpListenerResponse res, int statusCode, object payload)
        {
            var json = JsonSerializer.Serialize(payload);
            await WriteRawJsonAsync(res, statusCode, json).ConfigureAwait(false);
        }

        private static async Task WriteRawJsonAsync(HttpListenerResponse res, int statusCode, string json)
        {
            res.StatusCode = statusCode;
            var bytes = Encoding.UTF8.GetBytes(json);
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            res.Close();
        }

        private void Log(string msg) => LogMessage?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");
    }
}
