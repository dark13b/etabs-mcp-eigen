using System.Globalization;
using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Threading;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway : IEtabsPhase5ModelingGateway
{
    internal const string GridLinesTableKey = "Grid Definitions - Grid Lines";

    private static readonly string[] GridLinesTableFields =
    [
        "Name", "LineType", "ID", "Ordinate", "Angle", "X1", "Y1", "X2", "Y2", "BubbleLoc", "Visible"
    ];

    private static readonly HashSet<string> AllowedGridLineTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "X (Cartesian)",
        "Y (Cartesian)",
        "General (Cartesian)"
    };

    private static readonly HashSet<string> AllowedBubbleLocations = new(StringComparer.OrdinalIgnoreCase)
    {
        "Start",
        "End",
        "Both",
        "None"
    };

    // =========================================================================
    // GAP-15: Grid Line Authoring via Interactive Database Editing
    // =========================================================================

    public Task<SetGridLinesResult> SetGridLinesAsync(
        SetGridLinesRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateGridLinesRequest(request);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            var numFatal = 0;
            var numErrors = 0;
            var numWarnings = 0;
            var numInfo = 0;
            var importLog = string.Empty;

            try
            {
                var tableVersion = 1;
                string[] existingFields = [];
                var existingRecords = 0;
                string[] existingData = [];
                var readRet = model.DatabaseTables.GetTableForEditingArray(
                    GridLinesTableKey,
                    string.Empty,
                    ref tableVersion,
                    ref existingFields,
                    ref existingRecords,
                    ref existingData);

                if (readRet != 0)
                {
                    throw new EtabsMcpException(
                        ErrorCode.ApiCallFailed,
                        $"DatabaseTables.GetTableForEditingArray('{GridLinesTableKey}') failed with return code {readRet}; failing closed to protect existing grid systems.");
                }

                var fields = existingFields is { Length: > 0 }
                    ? existingFields
                    : GridLinesTableFields;

                var mergedRows = BuildMergedGridLineRows(
                    request,
                    fields,
                    existingRecords,
                    existingData ?? [],
                    meters => FromCanonicalLength(meters, length));

                var flatData = mergedRows.SelectMany(row => row).ToArray();
                var setFields = fields.ToArray();
                RequireSuccess(
                    "DatabaseTables.SetTableForEditingArray(GridLines)",
                    model.DatabaseTables.SetTableForEditingArray(
                        GridLinesTableKey,
                        ref tableVersion,
                        ref setFields,
                        mergedRows.Count,
                        ref flatData));

                RequireSuccess(
                    "DatabaseTables.ApplyEditedTables(GridLines)",
                    model.DatabaseTables.ApplyEditedTables(
                        true,
                        ref numFatal,
                        ref numErrors,
                        ref numWarnings,
                        ref numInfo,
                        ref importLog));

                if (numFatal > 0 || numErrors > 0)
                {
                    TryCancelTableEditing(model);
                    throw new EtabsMcpException(
                        ErrorCode.ApiCallFailed,
                        $"ApplyEditedTables for '{GridLinesTableKey}' reported fatal={numFatal}, errors={numErrors}: {ModelTextSanitizer.SanitizeDisplayText(importLog)}");
                }
            }
            catch
            {
                TryCancelTableEditing(model);
                throw;
            }

            // Verified readback via native cGridSys.GetGridSysCartesian.
            double ox = 0, oy = 0, rz = 0, bubble = 0;
            var storyDef = true;
            string top = string.Empty, bot = string.Empty;
            var color = 0;
            int numX = 0, numY = 0, numGen = 0;
            string[] idX = [], bubX = [], idY = [], bubY = [], idGen = [], bubGen = [];
            double[] ordX = [], ordY = [], gx1 = [], gy1 = [], gx2 = [], gy2 = [];
            bool[] visX = [], visY = [], visGen = [];

            RequireSuccess(
                "GridSys.GetGridSysCartesian",
                model.GridSys.GetGridSysCartesian(
                    request.GridSystemName,
                    ref ox, ref oy, ref rz,
                    ref storyDef, ref top, ref bot, ref bubble, ref color,
                    ref numX, ref idX, ref ordX, ref visX, ref bubX,
                    ref numY, ref idY, ref ordY, ref visY, ref bubY,
                    ref numGen, ref idGen, ref gx1, ref gy1, ref gx2, ref gy2, ref visGen, ref bubGen));

            return new SetGridLinesResult(
                ModelTextSanitizer.PreserveIdentifier(request.GridSystemName),
                numX,
                numY,
                numGen,
                numFatal,
                numErrors,
                numWarnings);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // GAP-18: Group Definitions & Object Membership
    // =========================================================================

    public Task<IReadOnlyList<GroupDetailsInfo>> ReadGroupsWithMembersAsync(
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<GroupDetailsInfo>>(model =>
        {
            var groupNames = ReadNames(model.GroupDef.GetNameList, "GroupDef.GetNameList");
            var results = new List<GroupDetailsInfo>(groupNames.Length);
            foreach (var groupName in groupNames)
            {
                var count = 0;
                int[] objectTypes = [];
                string[] objectNames = [];
                var ret = model.GroupDef.GetAssignments(groupName, ref count, ref objectTypes, ref objectNames);
                var members = ret == 0 && count > 0
                    ? Enumerable.Range(0, count).Select(i => new GroupAssignmentMember(
                        MapGroupObjectType(objectTypes.ElementAtOrDefault(i)),
                        ModelTextSanitizer.PreserveIdentifier(objectNames.ElementAtOrDefault(i) ?? string.Empty))).ToArray()
                    : [];

                results.Add(new GroupDetailsInfo(ModelTextSanitizer.PreserveIdentifier(groupName), members));
            }

            return results;
        }, isFullSnapshot: false, cancellationToken);

    public Task SetGroupAsync(string name, int color = -1, CancellationToken cancellationToken = default)
    {
        RequireNonEmptyParameter(name, nameof(name));
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("GroupDef.SetGroup_1", model.GroupDef.SetGroup_1(name.Trim(), color));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task DeleteGroupAsync(string name, CancellationToken cancellationToken = default)
    {
        RequireNonEmptyParameter(name, nameof(name));
        var trimmed = name.Trim();
        if (string.Equals(trimmed, "All", StringComparison.OrdinalIgnoreCase))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidIdentifier,
                "Cannot delete ETABS built-in group 'All'.");
        }

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("GroupDef.Delete", model.GroupDef.Delete(trimmed));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<GroupMembershipResult> SetGroupMembershipAsync(
        GroupMembershipRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupMembershipRequest(request);
        var normalizedType = NormalizeGroupObjectType(request.ObjectType);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var groupName = request.GroupName.Trim();
            foreach (var objName in request.ObjectNames)
            {
                var trimmedObj = objName.Trim();
                var ret = normalizedType switch
                {
                    "Point" => model.PointObj.SetGroupAssign(trimmedObj, groupName, request.Remove, eItemType.Objects),
                    "Frame" => model.FrameObj.SetGroupAssign(trimmedObj, groupName, request.Remove, eItemType.Objects),
                    "Area" => model.AreaObj.SetGroupAssign(trimmedObj, groupName, request.Remove, eItemType.Objects),
                    "Link" => model.LinkObj.SetGroupAssign(trimmedObj, groupName, request.Remove, eItemType.Objects),
                    _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported group assignment object type '{request.ObjectType}'.")
                };

                RequireSuccess($"{normalizedType}Obj.SetGroupAssign", ret);
            }

            return new GroupMembershipResult(
                ModelTextSanitizer.PreserveIdentifier(groupName),
                normalizedType,
                request.ObjectNames.Count,
                request.Remove);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // RC-14: Explicit Safe Unused Template Definition Cleanup
    // =========================================================================

    public Task<UnusedDefinitionCleanupResult> CleanupUnusedDefinitionsAsync(
        UnusedDefinitionCleanupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var excludeSet = new HashSet<string>(
                (request.ExcludeNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
                StringComparer.OrdinalIgnoreCase);

            // 1. Independently scan all model objects to prove zero references.
            var usedFrameSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var frameNames = ReadNames(model.FrameObj.GetNameList, "FrameObj.GetNameList");
            foreach (var frameName in frameNames)
            {
                var sec = string.Empty;
                var autoSel = string.Empty;
                if (model.FrameObj.GetSection(frameName, ref sec, ref autoSel) == 0)
                {
                    if (!string.IsNullOrWhiteSpace(sec)) usedFrameSections.Add(sec.Trim());
                    if (!string.IsNullOrWhiteSpace(autoSel)) usedFrameSections.Add(autoSel.Trim());
                }
            }

            var usedAreaSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var areaNames = ReadNames(model.AreaObj.GetNameList, "AreaObj.GetNameList");
            foreach (var areaName in areaNames)
            {
                var prop = string.Empty;
                if (model.AreaObj.GetProperty(areaName, ref prop) == 0 && !string.IsNullOrWhiteSpace(prop))
                {
                    usedAreaSections.Add(prop.Trim());
                }
            }

            // Classify frame sections into auto-select vs standard (delete auto-select first!).
            var allFrameCount = 0;
            string[] allFrameSections = [];
            RequireSuccess("PropFrame.GetNameList", model.PropFrame.GetNameList(ref allFrameCount, ref allFrameSections, 0));
            var autoSelectFrameSections = new List<string>();
            var standardFrameSections = new List<string>();
            foreach (var sec in allFrameSections.Take(allFrameCount))
            {
                var propType = default(eFramePropType);
                if (model.PropFrame.GetTypeOAPI(sec, ref propType) == 0 && propType == eFramePropType.Auto)
                {
                    autoSelectFrameSections.Add(sec);
                }
                else
                {
                    standardFrameSections.Add(sec);
                }
            }

            var allAreaCount = 0;
            string[] allAreaSections = [];
            RequireSuccess("PropArea.GetNameList", model.PropArea.GetNameList(ref allAreaCount, ref allAreaSections, 0));
            var areaSectionList = allAreaSections.Take(allAreaCount).ToArray();

            var allMaterials = ReadMaterialsCore(model).Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            var deletedFrames = new List<string>();
            var deletedAreas = new List<string>();
            var deletedMaterials = new List<string>();
            var skippedInUse = new List<string>();
            var refusedByEtabs = new List<string>();

            // Pass 1 & 2: Auto-select frame sections, then standard frame sections.
            if (request.CleanFrameSections)
            {
                foreach (var sec in autoSelectFrameSections.Concat(standardFrameSections))
                {
                    if (usedFrameSections.Contains(sec) || excludeSet.Contains(sec))
                    {
                        skippedInUse.Add($"frame_section:{sec}");
                        continue;
                    }

                    if (request.DryRun)
                    {
                        deletedFrames.Add(sec);
                    }
                    else if (model.PropFrame.Delete(sec) == 0)
                    {
                        deletedFrames.Add(sec);
                    }
                    else
                    {
                        refusedByEtabs.Add($"frame_section:{sec}");
                    }
                }
            }

            // Pass 3: Unused area sections.
            if (request.CleanAreaSections)
            {
                foreach (var sec in areaSectionList)
                {
                    if (usedAreaSections.Contains(sec) || excludeSet.Contains(sec))
                    {
                        skippedInUse.Add($"area_section:{sec}");
                        continue;
                    }

                    if (request.DryRun)
                    {
                        deletedAreas.Add(sec);
                    }
                    else if (model.PropArea.Delete(sec) == 0)
                    {
                        deletedAreas.Add(sec);
                    }
                    else
                    {
                        refusedByEtabs.Add($"area_section:{sec}");
                    }
                }
            }

            // Pass 4: Re-scan remaining sections to collect all referenced materials (including rebar materials).
            if (request.CleanMaterials)
            {
                var deletedFrameSet = new HashSet<string>(deletedFrames, StringComparer.OrdinalIgnoreCase);
                var deletedAreaSet = new HashSet<string>(deletedAreas, StringComparer.OrdinalIgnoreCase);
                var usedMaterials = CollectReferencedMaterials(model, deletedFrameSet, deletedAreaSet, request.DryRun);

                foreach (var mat in allMaterials)
                {
                    if (usedMaterials.Contains(mat) || excludeSet.Contains(mat))
                    {
                        skippedInUse.Add($"material:{mat}");
                        continue;
                    }

                    if (request.DryRun)
                    {
                        deletedMaterials.Add(mat);
                    }
                    else if (model.PropMaterial.Delete(mat) == 0)
                    {
                        deletedMaterials.Add(mat);
                    }
                    else
                    {
                        refusedByEtabs.Add($"material:{mat}");
                    }
                }
            }

            return new UnusedDefinitionCleanupResult(
                request.DryRun,
                deletedFrames,
                deletedAreas,
                deletedMaterials,
                skippedInUse,
                refusedByEtabs);
        }, FastCallTimeout, request.DryRun ? EtabsOperationKind.ReadOnly : EtabsOperationKind.Mutating, cancellationToken);
    }

    private static HashSet<string> CollectReferencedMaterials(
        cSapModel model,
        HashSet<string> simulatedDeletedFrames,
        HashSet<string> simulatedDeletedAreas,
        bool isDryRun)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var frameCount = 0;
        string[] frameSections = [];
        if (model.PropFrame.GetNameList(ref frameCount, ref frameSections, 0) == 0)
        {
            foreach (var sec in frameSections.Take(frameCount))
            {
                if (isDryRun && simulatedDeletedFrames.Contains(sec)) continue;
                var mat = string.Empty;
                if (model.PropFrame.GetMaterial(sec, ref mat) == 0 && !string.IsNullOrWhiteSpace(mat))
                {
                    used.Add(mat.Trim());
                }

                // Also check beam/column rebar materials.
                var rebarType = ReadSectionRebarTypeCore(model, sec);
                if (rebarType == ConcreteRebarDesignType.Beam)
                {
                    string mLong = string.Empty, mConf = string.Empty;
                    double ct = 0, cb = 0, tl = 0, tr = 0, bl = 0, br = 0;
                    if (model.PropFrame.GetRebarBeam(sec, ref mLong, ref mConf, ref ct, ref cb, ref tl, ref tr, ref bl, ref br) == 0)
                    {
                        if (!string.IsNullOrWhiteSpace(mLong)) used.Add(mLong.Trim());
                        if (!string.IsNullOrWhiteSpace(mConf)) used.Add(mConf.Trim());
                    }
                }
                else if (rebarType == ConcreteRebarDesignType.Column)
                {
                    string mLong = string.Empty, mConf = string.Empty, rSize = string.Empty, tSize = string.Empty;
                    int pat = 0, conf = 0, nC = 0, n3 = 0, n2 = 0, t2 = 0, t3 = 0;
                    double cov = 0, sp = 0;
                    var toDes = false;
                    if (model.PropFrame.GetRebarColumn(sec, ref mLong, ref mConf, ref pat, ref conf, ref cov, ref nC, ref n3, ref n2, ref rSize, ref tSize, ref sp, ref t2, ref t3, ref toDes) == 0)
                    {
                        if (!string.IsNullOrWhiteSpace(mLong)) used.Add(mLong.Trim());
                        if (!string.IsNullOrWhiteSpace(mConf)) used.Add(mConf.Trim());
                    }
                }
            }
        }

        var areaCount = 0;
        string[] areaSections = [];
        if (model.PropArea.GetNameList(ref areaCount, ref areaSections, 0) == 0)
        {
            foreach (var sec in areaSections.Take(areaCount))
            {
                if (isDryRun && simulatedDeletedAreas.Contains(sec)) continue;
                var slabType = eSlabType.Slab;
                var wallType = eWallPropType.Specified;
                var deckType = eDeckType.Filled;
                var shellType = eShellType.ShellThin;
                var mat = string.Empty;
                var thick = 0d;
                var color = 0;
                string notes = string.Empty, guid = string.Empty;

                if (model.PropArea.GetSlab(sec, ref slabType, ref shellType, ref mat, ref thick, ref color, ref notes, ref guid) == 0
                    && !string.IsNullOrWhiteSpace(mat))
                {
                    used.Add(mat.Trim());
                }
                else if (model.PropArea.GetWall(sec, ref wallType, ref shellType, ref mat, ref thick, ref color, ref notes, ref guid) == 0
                    && !string.IsNullOrWhiteSpace(mat))
                {
                    used.Add(mat.Trim());
                }
                else if (model.PropArea.GetDeck(sec, ref deckType, ref shellType, ref mat, ref thick, ref color, ref notes, ref guid) == 0
                    && !string.IsNullOrWhiteSpace(mat))
                {
                    used.Add(mat.Trim());
                }
            }
        }

        return used;
    }

    // =========================================================================
    // Testable Internal Pure Helpers (Zero Live COM Required)
    // =========================================================================

    internal static void ValidateGridLinesRequest(SetGridLinesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireNonEmptyParameter(request.GridSystemName, nameof(request.GridSystemName));
        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_grid_lines requires at least one grid line entry.");
        }

        foreach (var line in request.Lines)
        {
            RequireNonEmptyParameter(line.Id, nameof(line.Id));
            var normalizedType = NormalizeGridLineType(line.LineType);
            if (!AllowedBubbleLocations.Contains(line.BubbleLocation ?? string.Empty))
            {
                throw new EtabsMcpException(
                    ErrorCode.InvalidFilter,
                    $"Grid line '{line.Id}' bubbleLocation must be Start, End, Both, or None (received '{line.BubbleLocation}').");
            }

            if (normalizedType is "X (Cartesian)" or "Y (Cartesian)")
            {
                if (!line.OrdinateMeters.HasValue || !double.IsFinite(line.OrdinateMeters.Value))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Grid line '{line.Id}' ({normalizedType}) requires a finite ordinateMeters.");
                }
            }
            else
            {
                if (!line.X1Meters.HasValue || !line.Y1Meters.HasValue || !line.X2Meters.HasValue || !line.Y2Meters.HasValue
                    || !double.IsFinite(line.X1Meters.Value) || !double.IsFinite(line.Y1Meters.Value)
                    || !double.IsFinite(line.X2Meters.Value) || !double.IsFinite(line.Y2Meters.Value))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"General grid line '{line.Id}' requires finite x1Meters, y1Meters, x2Meters, y2Meters.");
                }
            }
        }
    }

    internal static string NormalizeGridLineType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Grid line type is required ('X (Cartesian)', 'Y (Cartesian)', or 'General (Cartesian)').");
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("X", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("X (Cartesian)", StringComparison.OrdinalIgnoreCase))
        {
            return "X (Cartesian)";
        }

        if (trimmed.Equals("Y", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("Y (Cartesian)", StringComparison.OrdinalIgnoreCase))
        {
            return "Y (Cartesian)";
        }

        if (trimmed.Equals("General", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("General (Cartesian)", StringComparison.OrdinalIgnoreCase))
        {
            return "General (Cartesian)";
        }

        throw new EtabsMcpException(
            ErrorCode.InvalidFilter,
            $"Unsupported grid line type '{raw}'. Allowed values: 'X (Cartesian)', 'Y (Cartesian)', 'General (Cartesian)'.");
    }

    internal static List<string[]> BuildMergedGridLineRows(
        SetGridLinesRequest request,
        string[] fields,
        int existingRecords,
        string[] existingData,
        Func<double, double> convertMetersToModelLength)
    {
        var colCount = fields.Length;
        var fieldIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var c = 0; c < colCount; c++)
        {
            fieldIdx[fields[c]] = c;
        }

        var rows = new List<string[]>();
        var targetSys = request.GridSystemName.Trim();

        // Keep rows belonging to other grid systems (and existing rows for this system if ReplaceExistingForSystem == false).
        if (existingRecords > 0 && existingData.Length >= existingRecords * colCount && fieldIdx.TryGetValue("Name", out var nameCol))
        {
            for (var r = 0; r < existingRecords; r++)
            {
                var row = new string[colCount];
                Array.Copy(existingData, r * colCount, row, 0, colCount);
                var rowSys = row[nameCol]?.Trim() ?? string.Empty;
                if (request.ReplaceExistingForSystem && string.Equals(rowSys, targetSys, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                rows.Add(row);
            }
        }

        foreach (var line in request.Lines)
        {
            var row = new string[colCount];
            Array.Fill(row, string.Empty);

            void SetCell(string colName, string val)
            {
                if (fieldIdx.TryGetValue(colName, out var idx))
                {
                    row[idx] = val;
                }
            }

            var lineType = NormalizeGridLineType(line.LineType);
            SetCell("Name", targetSys);
            SetCell("LineType", lineType);
            SetCell("ID", line.Id.Trim());
            if (line.OrdinateMeters.HasValue)
            {
                SetCell("Ordinate", convertMetersToModelLength(line.OrdinateMeters.Value).ToString("G17", CultureInfo.InvariantCulture));
            }

            if (line.AngleDegrees.HasValue)
            {
                SetCell("Angle", line.AngleDegrees.Value.ToString("G17", CultureInfo.InvariantCulture));
            }

            if (line.X1Meters.HasValue) SetCell("X1", convertMetersToModelLength(line.X1Meters.Value).ToString("G17", CultureInfo.InvariantCulture));
            if (line.Y1Meters.HasValue) SetCell("Y1", convertMetersToModelLength(line.Y1Meters.Value).ToString("G17", CultureInfo.InvariantCulture));
            if (line.X2Meters.HasValue) SetCell("X2", convertMetersToModelLength(line.X2Meters.Value).ToString("G17", CultureInfo.InvariantCulture));
            if (line.Y2Meters.HasValue) SetCell("Y2", convertMetersToModelLength(line.Y2Meters.Value).ToString("G17", CultureInfo.InvariantCulture));
            SetCell("BubbleLoc", line.BubbleLocation);
            SetCell("Visible", line.Visible ? "Yes" : "No");
            rows.Add(row);
        }

        return rows;
    }

    internal static void ValidateGroupMembershipRequest(GroupMembershipRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireNonEmptyParameter(request.GroupName, nameof(request.GroupName));
        _ = NormalizeGroupObjectType(request.ObjectType);
        if (request.ObjectNames is null || request.ObjectNames.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Group membership assignment requires at least one object name.");
        }

        foreach (var objName in request.ObjectNames)
        {
            RequireNonEmptyParameter(objName, nameof(request.ObjectNames));
        }
    }

    internal static string NormalizeGroupObjectType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Group assignment objectType is required (Point, Frame, Area, Link).");
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "point" or "joint" => "Point",
            "frame" => "Frame",
            "area" or "shell" => "Area",
            "link" => "Link",
            _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported group assignment objectType '{raw}'. Allowed values: Point, Frame, Area, Link.")
        };
    }

    internal static string MapGroupObjectType(int code) => code switch
    {
        1 => "Point",
        2 => "Frame",
        3 => "Cable",
        4 => "Tendon",
        5 => "Area",
        6 => "Solid",
        7 => "Link",
        _ => $"Unknown({code})"
    };
}
