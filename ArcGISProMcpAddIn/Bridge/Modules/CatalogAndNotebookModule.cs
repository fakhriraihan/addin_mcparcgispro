using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGIS.Core.Data;
using ArcGIS.Desktop.Catalog;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Core.Geoprocessing;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class CatalogAndNotebookModule : IToolModule
    {
        public string Category => "Catalog Pane, @ Mentions & ArcGIS Notebooks";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_catalog_items", "Catalog Pane, @ Mentions & ArcGIS Notebooks",
                "Browse or search ArcGIS Pro Catalog Pane connections: File Geodatabases (.gdb), Enterprise Databases (.sde), GeoPackages/SQLite, Folder Connections, feature classes/tables inside databases, ArcGIS Notebooks (.ipynb), and Python scripts (.py/.pyt).",
                new Dictionary<string, object>
                {
                    ["query"] = Prop("string", "Optional fuzzy filter or @mention token (e.g. '@gdb', 'jalan', '.ipynb', 'sde')."),
                    ["include_gdb_contents"] = Prop("boolean", "Enumerate feature classes and tables inside connected Geodatabases (default true)."),
                    ["include_folder_files"] = Prop("boolean", "Scan GIS & script files inside connected Catalog folders (default true)."),
                    ["limit"] = Prop("integer", "Maximum items returned per section (default 100).")
                }, Array.Empty<string>()),

            new("arcgis_catalog_connect", "Catalog Pane, @ Mentions & ArcGIS Notebooks",
                "Add/connect a folder, database (.gdb, .sde, .gpkg), toolbox (.tbx/.atbx/.pyt), or ArcGIS Notebook (.ipynb) into ArcGIS Pro's Catalog Pane, or add a catalog dataset directly to the active Map.",
                new Dictionary<string, object>
                {
                    ["path"] = Prop("string", "Full path to folder, .gdb, .sde, dataset, toolbox, or .ipynb file."),
                    ["add_to_map"] = Prop("boolean", "Also add dataset as a layer/table to the active Map/Scene (default false)."),
                    ["group_layer"] = Prop("string", "Optional GroupLayer name when add_to_map=true.")
                }, new[] { "path" }),

            new("arcgis_open_notebook_in_pro", "Catalog Pane, @ Mentions & ArcGIS Notebooks",
                "Register an ArcGIS Notebook (.ipynb) in the active ArcGIS Pro project Catalog and open it directly in ArcGIS Pro's Notebook UI pane.",
                new Dictionary<string, object>
                {
                    ["notebook_path"] = Prop("string", "Full path to the .ipynb ArcGIS Notebook file.")
                }, new[] { "notebook_path" }),

            new("arcgis_check_license_info", "Catalog Pane, @ Mentions & ArcGIS Notebooks",
                "Check the active ArcGIS Pro license level (Basic/Standard/Advanced) and installed extension availability via in-process ArcPy so tools can route cleanly between ArcPy and headless open-source Python GIS.",
                new Dictionary<string, object>(), Array.Empty<string>())
        };

        private static readonly HashSet<string> GisFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".shp", ".gpkg", ".geojson", ".json", ".kml", ".kmz", ".tif", ".tiff", ".img",
            ".nc", ".las", ".laz", ".csv", ".dbf", ".lyrx", ".sde", ".sqlite", ".ipynb", ".py", ".pyt", ".tbx", ".atbx"
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_catalog_items" => ListCatalogItemsAsync(args),
                "arcgis_catalog_connect" => ConnectCatalogItemAsync(args),
                "arcgis_open_notebook_in_pro" => OpenNotebookInProAsync(args),
                "arcgis_check_license_info" => CheckLicenseInfoAsync(),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static Task<JsonObject> ListCatalogItemsAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var proj = Project.Current ?? throw new InvalidOperationException("No ArcGIS Pro project is open.");
                var rawQuery = (GetString(args, "query") ?? "").Trim().TrimStart('@', '/');
                var includeGdb = GetBool(args, "include_gdb_contents", defaultValue: true);
                var includeFolders = GetBool(args, "include_folder_files", defaultValue: true);
                var limit = Math.Clamp(GetInt(args, "limit") ?? 100, 5, 500);

                bool Matches(string text) =>
                    string.IsNullOrEmpty(rawQuery) ||
                    text.Contains(rawQuery, StringComparison.OrdinalIgnoreCase);

                // 1. Active Map layers & their backing data sources (for @layer/<name>)
                var layers = new List<object>();
                if (MapView.Active?.Map != null)
                {
                    foreach (var l in MapView.Active.Map.GetLayersAsFlattenedList())
                    {
                        string? dsPath = null;
                        if (l is FeatureLayer fl)
                        {
                            try { using var fc = fl.GetFeatureClass(); using var ds = fc?.GetDatastore(); dsPath = ds != null && fc != null ? Path.Combine(ds.GetPath().LocalPath, fc.GetName()) : null; }
                            catch { }
                        }
                        if (Matches(l.Name) || (dsPath != null && Matches(dsPath)))
                        {
                            layers.Add(new { mention = $"@layer/{l.Name}", name = l.Name, type = l.GetType().Name, path = dsPath ?? l.URI });
                            if (layers.Count >= limit) break;
                        }
                    }
                }

                // 2. Geodatabases & Enterprise SDE Connections (@gdb/<db>/<dataset>)
                var databases = new List<object>();
                foreach (var gdbItem in proj.GetItems<GDBProjectItem>())
                {
                    var fcNames = new List<string>();
                    var tblNames = new List<string>();
                    if (includeGdb)
                    {
                        try
                        {
                            using var ds = gdbItem.GetDatastore();
                            if (ds is Geodatabase gdb)
                            {
                                fcNames = gdb.GetDefinitions<FeatureClassDefinition>()
                                    .Select(d => d.GetName())
                                    .Where(n => Matches(n) || Matches(gdbItem.Name))
                                    .Take(limit)
                                    .ToList();
                                tblNames = gdb.GetDefinitions<TableDefinition>()
                                    .Select(d => d.GetName())
                                    .Where(n => Matches(n) || Matches(gdbItem.Name))
                                    .Take(limit)
                                    .ToList();
                            }
                        }
                        catch { }
                    }

                    if (Matches(gdbItem.Name) || Matches(gdbItem.Path) || fcNames.Count > 0 || tblNames.Count > 0)
                    {
                        databases.Add(new
                        {
                            mention = $"@gdb/{gdbItem.Name}",
                            name = gdbItem.Name,
                            path = gdbItem.Path,
                            isDefault = string.Equals(gdbItem.Path, proj.DefaultGeodatabasePath, StringComparison.OrdinalIgnoreCase),
                            featureClasses = fcNames,
                            tables = tblNames
                        });
                    }
                }

                // 3. Connected Catalog Folders & Project Home Folder (@folder/<conn>/<file>, @notebook/<name>)
                var folders = new List<object>();
                var notebooksAndScripts = new List<object>();
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                var folderRoots = proj.GetItems<FolderConnectionProjectItem>()
                    .Select(f => (Alias: f.Name, DirPath: f.Path))
                    .ToList();

                if (!string.IsNullOrWhiteSpace(proj.HomeFolderPath) && Directory.Exists(proj.HomeFolderPath))
                    folderRoots.Insert(0, (Alias: "home", DirPath: proj.HomeFolderPath));

                foreach (var (alias, dirPath) in folderRoots)
                {
                    if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath)) continue;
                    var discoveredFiles = new List<object>();

                    if (includeFolders)
                    {
                        try
                        {
                            foreach (var entry in Directory.EnumerateFileSystemEntries(dirPath, "*", new EnumerationOptions
                            {
                                RecurseSubdirectories = true,
                                MaxRecursionDepth = 3,
                                IgnoreInaccessible = true
                            }))
                            {
                                var ext = Path.GetExtension(entry);
                                var isGdbDir = ext.Equals(".gdb", StringComparison.OrdinalIgnoreCase) && Directory.Exists(entry);
                                if (!isGdbDir && !GisFileExtensions.Contains(ext))
                                    continue;

                                if (!seenPaths.Add(entry)) continue;
                                var rel = Path.GetRelativePath(dirPath, entry).Replace('\\', '/');

                                if (ext.Equals(".ipynb", StringComparison.OrdinalIgnoreCase) ||
                                    ext.Equals(".py", StringComparison.OrdinalIgnoreCase) ||
                                    ext.Equals(".pyt", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (Matches(entry))
                                    {
                                        var kind = ext.Equals(".ipynb", StringComparison.OrdinalIgnoreCase) ? "notebook" : "script";
                                        notebooksAndScripts.Add(new
                                        {
                                            mention = $"@{kind}/{Path.GetFileName(entry)}",
                                            name = Path.GetFileName(entry),
                                            kind,
                                            path = entry
                                        });
                                    }
                                }

                                if (Matches(rel) || Matches(alias))
                                {
                                    discoveredFiles.Add(new
                                    {
                                        mention = $"@folder/{alias}/{rel}",
                                        relPath = rel,
                                        path = entry
                                    });
                                    if (discoveredFiles.Count >= limit) break;
                                }
                            }
                        }
                        catch { }
                    }

                    folders.Add(new
                    {
                        mention = $"@folder/{alias}",
                        alias,
                        path = dirPath,
                        items = discoveredFiles
                    });
                }

                return JsonResult(new
                {
                    project = proj.Name,
                    homeFolder = proj.HomeFolderPath,
                    defaultGdb = proj.DefaultGeodatabasePath,
                    layers,
                    databases,
                    folders,
                    notebooksAndScripts
                });
            });
        }

        private static Task<JsonObject> ConnectCatalogItemAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var proj = Project.Current ?? throw new InvalidOperationException("No ArcGIS Pro project is open.");
                var rawPath = RequireString(args, "path");
                var addToMap = GetBool(args, "add_to_map", defaultValue: false);
                var groupName = GetString(args, "group_layer");

                bool addedToCatalog = false;
                var item = ItemFactory.Instance.Create(rawPath);
                if (item is IProjectItem projItem)
                {
                    addedToCatalog = proj.AddItem(projItem);
                }

                string? addedLayerName = null;
                if (addToMap)
                {
                    var map = ResolveMap(null);
                    var ext = Path.GetExtension(rawPath).ToLowerInvariant();
                    var uri = new Uri(rawPath, UriKind.RelativeOrAbsolute);

                    if (ext is ".csv" or ".dbf" or ".txt")
                    {
                        var tbl = StandaloneTableFactory.Instance.CreateStandaloneTable(new StandaloneTableCreationParams(uri), map);
                        addedLayerName = tbl.Name;
                    }
                    else
                    {
                        ILayerContainerEdit container = map;
                        if (!string.IsNullOrWhiteSpace(groupName))
                        {
                            container = FindLayer(map, groupName!) as GroupLayer
                                        ?? throw new InvalidOperationException($"GroupLayer '{groupName}' not found.");
                        }
                        var lyr = LayerFactory.Instance.CreateLayer<Layer>(new LayerCreationParams(uri), container);
                        addedLayerName = lyr.Name;
                    }
                }

                return JsonResult(new
                {
                    path = rawPath,
                    addedToCatalog,
                    addedToMap = addedLayerName != null,
                    layerName = addedLayerName
                });
            });
        }

        private static Task<JsonObject> OpenNotebookInProAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var proj = Project.Current ?? throw new InvalidOperationException("No ArcGIS Pro project is open.");
                var nbPath = RequireString(args, "notebook_path");
                if (!File.Exists(nbPath))
                    throw new FileNotFoundException($"Notebook file not found: '{nbPath}'");

                bool registered = false;
                var item = ItemFactory.Instance.Create(nbPath);
                if (item is IProjectItem projItem)
                {
                    registered = proj.AddItem(projItem);
                }

                bool openedInPane = false;
                // Invoke Geoprocessing.OpenNotebook(nbPath) via reflection for cross-version safety across Pro 3.x
                var openMethod = typeof(Geoprocessing).GetMethod("OpenNotebook", new[] { typeof(string) });
                if (openMethod != null)
                {
                    openMethod.Invoke(null, new object[] { nbPath });
                    openedInPane = true;
                }

                return JsonResult(new
                {
                    notebookPath = nbPath,
                    registeredInCatalog = registered,
                    openedInProPane = openedInPane
                });
            });
        }

        private static async Task<JsonObject> CheckLicenseInfoAsync()
        {
            const string code = """
                import arcpy
                info = arcpy.GetInstallInfo()
                exts = ["Spatial", "3D", "GeoStats", "Network", "ImageAnalyst", "ImageExt", "DataInteroperability"]
                result = {
                    "product": info.get("ProductName"),
                    "version": info.get("Version"),
                    "licenseLevel": arcpy.ProductInfo(),
                    "extensions": {e: arcpy.CheckExtension(e) for e in exts}
                }
                """;
            var gpArgs = new JsonObject
            {
                ["python_code"] = code,
                ["mode"] = "in_process"
            };
            return await ArcGisToolsHandler.ExecuteToolAsync("arcgis_execute_arcpy", gpArgs).ConfigureAwait(false);
        }
    }
}
