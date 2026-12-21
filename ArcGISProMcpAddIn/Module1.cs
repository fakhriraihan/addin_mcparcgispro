using System;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGISProMcpAddIn.Bridge;

namespace ArcGISProMcpAddIn
{
    internal class Module1 : Module
    {
        private static Module1? _this;
        private LocalHttpBridge? _bridge;

        public static Module1 Current => _this ??= (Module1)FrameworkApplication.FindModule("ArcGISProMcpAddIn_Module");

        public LocalHttpBridge Bridge => _bridge ??= new LocalHttpBridge(GetConfiguredPort());

        protected override bool Initialize()
        {
            Bridge.Start();
            return base.Initialize();
        }

        protected override void Uninitialize()
        {
            _bridge?.Stop();
            base.Uninitialize();
        }

        private static int GetConfiguredPort()
        {
            var env = Environment.GetEnvironmentVariable("ARCGIS_MCP_PORT");
            if (int.TryParse(env, out var port) && port > 0 && port <= 65535)
                return port;
            return 50550;
        }
    }
}
