using System;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGISProMcpAddIn.Bridge;

namespace ArcGISProMcpAddIn.UI
{
    internal class McpDockpaneViewModel : DockPane
    {
        private const string DockPaneId = "ArcGISProMcpAddIn_Dockpane";

        public McpDockpaneViewModel()
        {
            var bridge = Module1.Current.Bridge;
            bridge.LogMessage += msg => Application.Current?.Dispatcher.Invoke(() =>
            {
                Logs.Insert(0, msg);
                if (Logs.Count > 250) Logs.RemoveAt(Logs.Count - 1);
            });
            bridge.StatusChanged += () => Application.Current?.Dispatcher.Invoke(() =>
            {
                NotifyPropertyChanged(nameof(StatusText));
                NotifyPropertyChanged(nameof(ToggleButtonText));
                NotifyPropertyChanged(nameof(AllowArcPyExecution));
            });

            ToggleCommand = new RelayCommand(() =>
            {
                if (Module1.Current.Bridge.IsRunning)
                    Module1.Current.Bridge.Stop();
                else
                    Module1.Current.Bridge.Start();
            });

            ClearLogsCommand = new RelayCommand(() => Logs.Clear());
            CopyVsCodeConfigCommand = new RelayCommand(() => CopyConfigToClipboard("vscode"));
            CopyClaudeConfigCommand = new RelayCommand(() => CopyConfigToClipboard("claude"));
            CopyAntigravityConfigCommand = new RelayCommand(() => CopyConfigToClipboard("antigravity"));
        }

        public ObservableCollection<string> Logs { get; } = new ObservableCollection<string>();

        public string StatusText => Module1.Current.Bridge.IsRunning
            ? $"Running on http://127.0.0.1:{Module1.Current.Bridge.Port} ({ArcGisToolsHandler.ToolCount} tools)"
            : "Stopped";

        public string ToggleButtonText => Module1.Current.Bridge.IsRunning ? "Stop Bridge" : "Start Bridge";

        public bool AllowArcPyExecution
        {
            get => Module1.Current.Bridge.AllowArcPyExecution;
            set
            {
                Module1.Current.Bridge.AllowArcPyExecution = value;
                NotifyPropertyChanged();
            }
        }

        public ICommand ToggleCommand { get; }
        public ICommand ClearLogsCommand { get; }
        public ICommand CopyVsCodeConfigCommand { get; }
        public ICommand CopyClaudeConfigCommand { get; }
        public ICommand CopyAntigravityConfigCommand { get; }

        private void CopyConfigToClipboard(string client)
        {
            var port = Module1.Current.Bridge.Port;
            var serverEntry = new
            {
                command = "python",
                args = new[] { @"<PATH_TO_REPO>\mcp_bridge\server.py" },
                env = new { ARCGIS_MCP_URL = $"http://127.0.0.1:{port}" }
            };

            object config = client switch
            {
                "vscode" => new
                {
                    servers = new
                    {
                        arcgis_pro = new
                        {
                            type = "stdio",
                            command = serverEntry.command,
                            args = serverEntry.args,
                            env = serverEntry.env
                        }
                    }
                },
                _ => new
                {
                    mcpServers = new
                    {
                        arcgis_pro = serverEntry
                    }
                }
            };

            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            Clipboard.SetText(json);
            Logs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] Copied {client} MCP config to clipboard.");
        }

        internal static void Show()
        {
            var pane = FrameworkApplication.DockPaneManager.Find(DockPaneId);
            pane?.Activate();
        }
    }

    internal class ShowMcpDockpaneButton : Button
    {
        protected override void OnClick() => McpDockpaneViewModel.Show();
    }

    internal class ToggleServerButton : Button
    {
        protected override void OnClick()
        {
            if (Module1.Current.Bridge.IsRunning)
                Module1.Current.Bridge.Stop();
            else
                Module1.Current.Bridge.Start();
        }
    }

    internal sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        public RelayCommand(Action execute) => _execute = execute;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _execute();
    }
}
