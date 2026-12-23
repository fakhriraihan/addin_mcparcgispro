using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Editing;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using static ArcGISProMcpAddIn.Bridge.ToolHelpers;

namespace ArcGISProMcpAddIn.Bridge.Modules
{
    internal sealed class DataAndEditingModule : IToolModule
    {
        public string Category => "Data Schema, Spatial Query & Editing";

        private static readonly ToolDescriptor[] Tools =
        {
            new("arcgis_describe_dataset", "Data Schema, Spatial Query & Editing",
                "Inspect the complete schema of a FeatureLayer or StandaloneTable: fields (name, alias, type, length, nullable, editable, domain), OID/Shape fields, geometry type, Z/M support, CRS WKID, extent, and total row count.",
                new Dictionary<string, object>
                {
                    ["name"] = Prop("string", "FeatureLayer or StandaloneTable name in the map."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name (default: active map).")
                }, new[] { "name" }),

            new("arcgis_query_features", "Data Schema, Spatial Query & Editing",
                "Query rows/features from a FeatureLayer or StandaloneTable with SQL WHERE filter, field selection, ORDER BY, pagination, optional geometry/centroid output, and numeric summary statistics.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Name of the FeatureLayer or StandaloneTable."),
                    ["where"] = Prop("string", "SQL WHERE clause (default '1=1')."),
                    ["fields"] = ArrayProp("Optional list of field names to return (default: all non-geometry fields)."),
                    ["order_by"] = Prop("string", "Optional SQL ORDER BY clause, e.g. 'POPULATION DESC'."),
                    ["limit"] = Prop("integer", "Maximum rows to return (default 50, max 2000)."),
                    ["offset"] = Prop("integer", "Number of matching rows to skip for pagination (default 0)."),
                    ["selected_only"] = Prop("boolean", "Query only currently selected features on the layer (default false)."),
                    ["include_geometry"] = Prop("boolean", "Include feature centroid [x, y] and Esri JSON geometry (default false)."),
                    ["stats_field"] = Prop("string", "Optional numeric field name on which to compute count, min, max, sum, and mean across ALL matching rows."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "layer_name" }),

            new("arcgis_select_features", "Data Schema, Spatial Query & Editing",
                "Select features on a FeatureLayer by SQL WHERE attribute query AND/OR spatial relationship (Intersects, Contains, Within, Touches, Crosses) against another layer.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Target FeatureLayer name to select features on."),
                    ["method"] = EnumProp("Selection combination method (default NEW).", "NEW", "ADD", "REMOVE", "SUBSET", "SWITCH", "CLEAR"),
                    ["where"] = Prop("string", "Optional SQL WHERE filter (default '1=1')."),
                    ["spatial_rel"] = EnumProp("Optional spatial relationship against reference_layer.", "Intersects", "Contains", "Within", "Touches", "Crosses", "Overlaps", "EnvelopeIntersects"),
                    ["reference_layer"] = Prop("string", "Reference FeatureLayer whose geometry (selected features if any, otherwise all features) drives the spatial selection."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "layer_name" }),

            new("arcgis_edit_features", "Data Schema, Spatial Query & Editing",
                "Create, update, or delete features/rows inside an undoable ArcGIS Pro EditOperation transaction.",
                new Dictionary<string, object>
                {
                    ["layer_name"] = Prop("string", "Target FeatureLayer or StandaloneTable name."),
                    ["operation"] = EnumProp("Editing operation.", "create", "update", "delete"),
                    ["features"] = ObjectArrayProp("For 'create': array of objects with 'attributes' (object) and optional 'geometry' ({x, y} for point, {paths: [[[x,y],...]]} for line, {rings: [[[x,y],...]]} for polygon, or 'esri_json')."),
                    ["where"] = Prop("string", "For 'update' or 'delete': SQL WHERE clause matching target rows."),
                    ["object_ids"] = ArrayProp("For 'update' or 'delete': explicit list of ObjectIDs (alternative to 'where').", "integer"),
                    ["attributes"] = ObjectProp("For 'update': dictionary of field names and new values to apply to all matched rows."),
                    ["auto_save"] = Prop("boolean", "Immediately commit/save project edits to disk after operation succeeds (default false, keeping Undo available)."),
                    ["map_name"] = Prop("string", "Optional Map/Scene name.")
                }, new[] { "layer_name", "operation" }),

            new("arcgis_manage_edit_session", "Data Schema, Spatial Query & Editing",
                "Check unsaved edit status, save edits to geodatabase/shapefile, discard unsaved edits, or undo/redo the last operation.",
                new Dictionary<string, object>
                {
                    ["action"] = EnumProp("Edit session action.", "status", "save", "discard", "undo", "redo")
                }, new[] { "action" })
        };

        public IEnumerable<ToolDescriptor> GetTools() => Tools;

        public bool CanHandle(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<JsonObject> ExecuteAsync(string toolName, JsonObject args)
        {
            return toolName switch
            {
                "arcgis_describe_dataset" => DescribeDatasetAsync(args),
                "arcgis_query_features" => QueryFeaturesAsync(args),
                "arcgis_select_features" => SelectFeaturesAsync(args),
                "arcgis_edit_features" => EditFeaturesAsync(args),
                "arcgis_manage_edit_session" => ManageEditSessionAsync(args),
                _ => throw new ArgumentException($"Unsupported tool: {toolName}")
            };
        }

        private static Task<JsonObject> DescribeDatasetAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var targetName = RequireString(args, "name");

                var layer = map.GetLayersAsFlattenedList()
                    .FirstOrDefault(l => string.Equals(l.Name, targetName, StringComparison.OrdinalIgnoreCase));

                Table? table = null;
                FeatureLayer? fl = layer as FeatureLayer;
                StandaloneTable? st = null;

                if (fl != null)
                {
                    table = fl.GetTable();
                }
                else
                {
                    st = map.GetStandaloneTablesAsFlattenedList()
                        .FirstOrDefault(t => string.Equals(t.Name, targetName, StringComparison.OrdinalIgnoreCase));
                    if (st != null) table = st.GetTable();
                }

                if (table == null)
                    throw new InvalidOperationException($"No FeatureLayer or StandaloneTable named '{targetName}' found (or its data source is broken).");

                using (table)
                {
                    using var def = table.GetDefinition();
                    var fields = def.GetFields().Select(f => new
                    {
                        name = f.Name,
                        alias = f.AliasName,
                        type = f.FieldType.ToString(),
                        length = f.Length,
                        isNullable = f.IsNullable,
                        isEditable = f.IsEditable,
                        domain = f.GetDomain()?.GetName()
                    }).ToList();

                    string? shapeField = null;
                    string? geomType = null;
                    bool? hasZ = null;
                    bool? hasM = null;
                    int? wkid = null;
                    string? crsName = null;
                    object? extentObj = null;

                    if (def is FeatureClassDefinition fcDef)
                    {
                        shapeField = fcDef.GetShapeField();
                        geomType = fcDef.GetShapeType().ToString();
                        hasZ = fcDef.HasZ();
                        hasM = fcDef.HasM();
                        wkid = fcDef.GetSpatialReference()?.Wkid;
                        crsName = fcDef.GetSpatialReference()?.Name;

                        if (fl != null)
                        {
                            try
                            {
                                var ext = fl.QueryExtent();
                                if (ext != null)
                                    extentObj = new { xmin = ext.XMin, ymin = ext.YMin, xmax = ext.XMax, ymax = ext.YMax };
                            }
                            catch { }
                        }
                    }

                    return JsonResult(new
                    {
                        name = fl?.Name ?? st?.Name ?? targetName,
                        datasetName = table.GetName(),
                        isFeatureClass = def is FeatureClassDefinition,
                        objectIdField = def.HasObjectID() ? def.GetObjectIDField() : null,
                        shapeField,
                        geometryType = geomType,
                        hasZ,
                        hasM,
                        wkid,
                        crsName,
                        rowCount = table.GetCount(),
                        selectionCount = fl?.SelectionCount,
                        extent = extentObj,
                        fieldCount = fields.Count,
                        fields
                    });
                }
            });
        }

        private static Task<JsonObject> QueryFeaturesAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var name = RequireString(args, "layer_name");
                var where = GetString(args, "where") ?? "1=1";
                var orderBy = GetString(args, "order_by");
                var limit = Math.Clamp(GetInt(args, "limit") ?? 50, 1, 2000);
                var offset = Math.Max(GetInt(args, "offset") ?? 0, 0);
                var selectedOnly = GetBool(args, "selected_only", false);
                var includeGeom = GetBool(args, "include_geometry", false);
                var statsField = GetString(args, "stats_field");

                HashSet<string>? requestedFields = null;
                if (args["fields"] is JsonArray fArr && fArr.Count > 0)
                {
                    requestedFields = new HashSet<string>(
                        fArr.Select(x => x?.ToString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)),
                        StringComparer.OrdinalIgnoreCase);
                }

                var qf = new QueryFilter { WhereClause = where };
                if (!string.IsNullOrWhiteSpace(orderBy))
                    qf.PostfixClause = $"ORDER BY {orderBy}";

                var fl = map.GetLayersAsFlattenedList().OfType<FeatureLayer>()
                    .FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));

                RowCursor cursor;
                if (fl != null)
                {
                    cursor = selectedOnly ? fl.GetSelection().Search(qf, false) : fl.Search(qf);
                }
                else
                {
                    var st = FindStandaloneTable(map, name);
                    cursor = st.Search(qf);
                }

                var rows = new List<Dictionary<string, object?>>();
                long totalMatched = 0;
                long statsCount = 0;
                double statsSum = 0;
                double statsMin = double.PositiveInfinity;
                double statsMax = double.NegativeInfinity;

                using (cursor)
                {
                    while (cursor.MoveNext())
                    {
                        using var row = cursor.Current;

                        if (!string.IsNullOrWhiteSpace(statsField))
                        {
                            var idx = row.FindField(statsField!);
                            if (idx >= 0 && row[idx] is not null and not DBNull &&
                                double.TryParse(Convert.ToString(row[idx], CultureInfo.InvariantCulture),
                                    NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
                            {
                                statsCount++;
                                statsSum += num;
                                if (num < statsMin) statsMin = num;
                                if (num > statsMax) statsMax = num;
                            }
                        }

                        if (totalMatched >= offset && rows.Count < limit)
                        {
                            var dict = new Dictionary<string, object?>();
                            foreach (var field in row.GetFields())
                            {
                                if (field.FieldType is FieldType.Geometry or FieldType.Blob or FieldType.Raster)
                                    continue;
                                if (requestedFields != null && !requestedFields.Contains(field.Name))
                                    continue;

                                var rawVal = row[field.Name];
                                dict[field.Name] = NormalizeFieldValue(rawVal);
                            }

                            if (includeGeom && row is Feature feat)
                            {
                                var geom = feat.GetShape();
                                if (geom != null && !geom.IsEmpty)
                                {
                                    var centroid = GeometryEngine.Instance.Centroid(geom);
                                    dict["_centroid"] = new[] { centroid.X, centroid.Y };
                                    dict["_geometry_json"] = GeometryEngine.Instance.ExportToJson(JsonExportFlags.JsonExportSkipCRS, geom);
                                }
                            }

                            rows.Add(dict);
                        }

                        totalMatched++;
                        if (string.IsNullOrWhiteSpace(statsField) && rows.Count >= limit)
                            break;
                    }
                }

                object? statsSummary = null;
                if (!string.IsNullOrWhiteSpace(statsField))
                {
                    statsSummary = new
                    {
                        field = statsField,
                        nonNullCount = statsCount,
                        min = statsCount > 0 ? (double?)statsMin : null,
                        max = statsCount > 0 ? (double?)statsMax : null,
                        sum = statsCount > 0 ? (double?)statsSum : null,
                        mean = statsCount > 0 ? (double?)(statsSum / statsCount) : null
                    };
                }

                return JsonResult(new
                {
                    dataset = name,
                    where,
                    offset,
                    returned = rows.Count,
                    totalScanned = totalMatched,
                    statistics = statsSummary,
                    features = rows
                });
            });
        }

        private static Task<JsonObject> SelectFeaturesAsync(JsonObject args)
        {
            return QueuedTask.Run(() =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var fl = FindFeatureLayer(map, RequireString(args, "layer_name"));
                var methodStr = (GetString(args, "method") ?? "NEW").ToUpperInvariant();

                if (methodStr == "CLEAR")
                {
                    fl.ClearSelection();
                    return JsonResult(new { layer = fl.Name, method = "CLEAR", selectedCount = 0 });
                }

                if (methodStr == "SWITCH")
                {
                    fl.Select(new QueryFilter { WhereClause = "1=1" }, SelectionCombinationMethod.XOR);
                    return JsonResult(new { layer = fl.Name, method = "SWITCH", selectedCount = fl.SelectionCount });
                }

                var combMethod = methodStr switch
                {
                    "ADD" => SelectionCombinationMethod.Add,
                    "REMOVE" => SelectionCombinationMethod.Subtract,
                    "SUBSET" => SelectionCombinationMethod.And,
                    _ => SelectionCombinationMethod.New
                };

                var where = GetString(args, "where") ?? "1=1";
                var spatialRelStr = GetString(args, "spatial_rel");
                var refLayerName = GetString(args, "reference_layer");

                QueryFilter filter;
                if (!string.IsNullOrWhiteSpace(spatialRelStr) && !string.IsNullOrWhiteSpace(refLayerName))
                {
                    var refFl = FindFeatureLayer(map, refLayerName!);
                    var refGeoms = new List<Geometry>();
                    using (var refCursor = refFl.SelectionCount > 0 ? refFl.GetSelection().Search(null, false) : refFl.Search())
                    {
                        while (refCursor.MoveNext())
                        {
                            if (refCursor.Current is Feature rf && rf.GetShape() is Geometry g && !g.IsEmpty)
                                refGeoms.Add(g);
                        }
                    }

                    if (refGeoms.Count == 0)
                        throw new InvalidOperationException($"Reference layer '{refFl.Name}' contains no valid geometries.");

                    var unionGeom = refGeoms.Count == 1 ? refGeoms[0] : GeometryEngine.Instance.Union(refGeoms);
                    var rel = spatialRelStr!.ToLowerInvariant() switch
                    {
                        "contains" => SpatialRelationship.Contains,
                        "within" => SpatialRelationship.Within,
                        "touches" => SpatialRelationship.Touches,
                        "crosses" => SpatialRelationship.Crosses,
                        "overlaps" => SpatialRelationship.Overlaps,
                        "envelopeintersects" => SpatialRelationship.EnvelopeIntersects,
                        _ => SpatialRelationship.Intersects
                    };

                    filter = new SpatialQueryFilter
                    {
                        WhereClause = where,
                        FilterGeometry = unionGeom,
                        SpatialRelationship = rel
                    };
                }
                else
                {
                    filter = new QueryFilter { WhereClause = where };
                }

                var sel = fl.Select(filter, combMethod);
                return JsonResult(new
                {
                    layer = fl.Name,
                    method = methodStr,
                    where,
                    spatialRelationship = spatialRelStr,
                    referenceLayer = refLayerName,
                    selectedCount = sel.GetCount()
                });
            });
        }

        private static async Task<JsonObject> EditFeaturesAsync(JsonObject args)
        {
            var autoSave = GetBool(args, "auto_save", false);

            var editSummary = await QueuedTask.Run(async () =>
            {
                var map = ResolveMap(GetString(args, "map_name"));
                var name = RequireString(args, "layer_name");
                var operation = RequireString(args, "operation").ToLowerInvariant();

                var fl = map.GetLayersAsFlattenedList().OfType<FeatureLayer>()
                    .FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
                MapMember targetMember = (MapMember?)fl ?? FindStandaloneTable(map, name);

                var op = new EditOperation
                {
                    Name = $"MCP {operation} on {targetMember.Name}",
                    SelectNewFeatures = true
                };

                int affectedCount = 0;

                switch (operation)
                {
                    case "create":
                    {
                        var featArray = args["features"] as JsonArray
                                        ?? throw new ArgumentException("Parameter 'features' array is required for operation='create'.");

                        string shapeField = "SHAPE";
                        SpatialReference? sr = map.SpatialReference;
                        if (fl != null)
                        {
                            using var fc = fl.GetFeatureClass();
                            using var def = fc.GetDefinition();
                            shapeField = def.GetShapeField();
                            sr = def.GetSpatialReference() ?? sr;
                        }

                        foreach (var item in featArray)
                        {
                            if (item is not JsonObject featObj) continue;
                            var attrs = ExtractAttributeDictionary(featObj["attributes"] as JsonObject);

                            if (fl != null && featObj["geometry"] is JsonObject geomObj)
                            {
                                var geom = ParseGeometryFromJson(geomObj, sr);
                                if (geom != null)
                                    attrs[shapeField] = geom;
                            }

                            op.Create(targetMember, attrs);
                            affectedCount++;
                        }
                        break;
                    }

                    case "update":
                    {
                        var updateAttrs = ExtractAttributeDictionary(
                            args["attributes"] as JsonObject
                            ?? throw new ArgumentException("Parameter 'attributes' object is required for operation='update'."));

                        var oids = ResolveTargetObjectIds(fl, targetMember, args);
                        foreach (var oid in oids)
                        {
                            op.Modify(targetMember, oid, updateAttrs);
                            affectedCount++;
                        }
                        break;
                    }

                    case "delete":
                    {
                        var oids = ResolveTargetObjectIds(fl, targetMember, args);
                        if (oids.Count > 0)
                        {
                            op.Delete(targetMember, oids);
                            affectedCount = oids.Count;
                        }
                        break;
                    }

                    default:
                        throw new ArgumentException($"Unsupported edit operation '{operation}'.");
                }

                if (affectedCount == 0 || op.IsEmpty)
                {
                    return new
                    {
                        dataset = targetMember.Name,
                        operation,
                        affected = 0,
                        savedToDisk = false,
                        message = "No matching features/rows required modification."
                    };
                }

                var ok = await op.ExecuteAsync().ConfigureAwait(false);
                if (!ok)
                    throw new InvalidOperationException($"EditOperation failed: {op.ErrorMessage}");

                return new
                {
                    dataset = targetMember.Name,
                    operation,
                    affected = affectedCount,
                    savedToDisk = autoSave,
                    message = $"Successfully executed '{operation}' on {affectedCount} feature(s)/row(s)."
                };
            }).ConfigureAwait(false);

            if (autoSave && Project.Current != null && Project.Current.HasEdits)
            {
                await Project.Current.SaveEditsAsync().ConfigureAwait(false);
            }

            return JsonResult(editSummary);
        }

        private static async Task<JsonObject> ManageEditSessionAsync(JsonObject args)
        {
            var action = RequireString(args, "action").ToLowerInvariant();
            var proj = Project.Current ?? throw new InvalidOperationException("No active project.");
            var om = MapView.Active?.Map?.OperationManager;

            switch (action)
            {
                case "status":
                    return JsonResult(new
                    {
                        hasUnsavedEdits = proj.HasEdits,
                        canUndo = om?.CanUndo ?? false,
                        canRedo = om?.CanRedo ?? false
                    });

                case "save":
                {
                    var ok = await proj.SaveEditsAsync().ConfigureAwait(false);
                    return JsonResult(new { action = "save", success = ok, hasUnsavedEdits = proj.HasEdits });
                }

                case "discard":
                {
                    var ok = await proj.DiscardEditsAsync().ConfigureAwait(false);
                    return JsonResult(new { action = "discard", success = ok, hasUnsavedEdits = proj.HasEdits });
                }

                case "undo":
                {
                    if (om == null || !om.CanUndo)
                        return JsonResult(new { action = "undo", success = false, message = "Nothing to undo." });
                    await om.UndoAsync().ConfigureAwait(false);
                    return JsonResult(new { action = "undo", success = true });
                }

                case "redo":
                {
                    if (om == null || !om.CanRedo)
                        return JsonResult(new { action = "redo", success = false, message = "Nothing to redo." });
                    await om.RedoAsync().ConfigureAwait(false);
                    return JsonResult(new { action = "redo", success = true });
                }

                default:
                    throw new ArgumentException($"Unsupported edit session action '{action}'.");
            }
        }

        private static List<long> ResolveTargetObjectIds(FeatureLayer? fl, MapMember member, JsonObject args)
        {
            if (args["object_ids"] is JsonArray idArr && idArr.Count > 0)
            {
                var explicitIds = new List<long>();
                foreach (var node in idArr)
                {
                    if (node != null && long.TryParse(node.ToString(), out var id))
                        explicitIds.Add(id);
                }
                return explicitIds;
            }

            var where = GetString(args, "where");
            if (string.IsNullOrWhiteSpace(where))
                throw new ArgumentException("Provide either 'object_ids' or a non-empty 'where' clause for update/delete.");

            var qf = new QueryFilter { WhereClause = where };
            var results = new List<long>();

            using RowCursor cursor = fl != null
                ? fl.Search(qf)
                : ((StandaloneTable)member).Search(qf);

            while (cursor.MoveNext())
            {
                using var row = cursor.Current;
                results.Add(row.GetObjectID());
            }

            return results;
        }

        private static Dictionary<string, object> ExtractAttributeDictionary(JsonObject? obj)
        {
            var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (obj == null) return dict;

            foreach (var kv in obj)
            {
                if (kv.Value == null)
                {
                    dict[kv.Key] = DBNull.Value;
                }
                else if (kv.Value is JsonValue jv)
                {
                    if (jv.TryGetValue<long>(out var l)) dict[kv.Key] = l;
                    else if (jv.TryGetValue<double>(out var d)) dict[kv.Key] = d;
                    else if (jv.TryGetValue<bool>(out var b)) dict[kv.Key] = b;
                    else if (jv.TryGetValue<string>(out var s)) dict[kv.Key] = s;
                    else dict[kv.Key] = jv.ToString();
                }
                else
                {
                    dict[kv.Key] = kv.Value.ToJsonString();
                }
            }
            return dict;
        }

        private static Geometry? ParseGeometryFromJson(JsonObject geomObj, SpatialReference? defaultSr)
        {
            var wkid = GetInt(geomObj, "wkid");
            var sr = wkid.HasValue ? SpatialReferenceBuilder.CreateSpatialReference(wkid.Value) : defaultSr;

            if (GetString(geomObj, "esri_json") is string rawEsri && !string.IsNullOrWhiteSpace(rawEsri))
            {
                return GeometryEngine.Instance.ImportFromJson(JsonImportFlags.JsonImportDefaults, rawEsri);
            }

            if (GetDouble(geomObj, "x") is double x && GetDouble(geomObj, "y") is double y)
            {
                return GetDouble(geomObj, "z") is double z
                    ? MapPointBuilderEx.CreateMapPoint(x, y, z, sr)
                    : MapPointBuilderEx.CreateMapPoint(x, y, sr);
            }

            if (geomObj["paths"] != null || geomObj["rings"] != null)
            {
                return GeometryEngine.Instance.ImportFromJson(JsonImportFlags.JsonImportDefaults, geomObj.ToJsonString());
            }

            return null;
        }

        private static object? NormalizeFieldValue(object? raw)
        {
            return raw switch
            {
                null or DBNull => null,
                DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
                DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
                Guid g => g.ToString(),
                byte[] bytes => $"<byte[{bytes.Length}]>",
                _ => raw
            };
        }
    }
}
