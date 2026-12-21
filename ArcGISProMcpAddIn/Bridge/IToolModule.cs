using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace ArcGISProMcpAddIn.Bridge
{
    internal sealed record ToolDescriptor(
        string Name,
        string Category,
        string Description,
        Dictionary<string, object> Properties,
        string[] Required);

    internal interface IToolModule
    {
        string Category { get; }
        IEnumerable<ToolDescriptor> GetTools();
        bool CanHandle(string toolName);
        Task<JsonObject> ExecuteAsync(string toolName, JsonObject args);
    }
}
