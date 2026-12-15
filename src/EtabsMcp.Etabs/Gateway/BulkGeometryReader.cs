using System.Globalization;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Units;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.Etabs.Gateway;

/// <summary>
/// Implements all 4 geometry retrieval strategies (Targeted, BulkNative, DatabaseTables, Hybrid)
/// with strict fail-closed validation and zero silent default substitutions.
/// </summary>
internal static class BulkGeometryReader
{
    internal const string PointConnectivityTableKey = "Point Object Connectivity";
    internal const string JointRestraintTableKey = "Joint Assignments - Restraints";
    internal const string FrameConnectivityTableKey = "Frame Object Connectivity";
    internal const string ColumnConnectivityTableKey = "Column Object Connectivity";
    internal const string BeamConnectivityTableKey = "Beam Object Connectivity";
    internal const string BraceConnectivityTableKey = "Brace Object Connectivity";
    internal const string FrameSectionAssignmentsTableKey = "Frame Assignments - Section Properties";
    internal const string AreaConnectivityTableKey = "Area Object Connectivity";
    internal const string FloorConnectivityTableKey = "Floor Object Connectivity";
    internal const string WallConnectivityTableKey = "Wall Object Connectivity";
    internal const string AreaSectionAssignmentsTableKey = "Area Assignments - Section Properties";

    public static List<PointInfo> ReadPoints(IEtabsNativeGeometrySource source, EtabsReadStrategy strategy)
    {
        TelemetryContext.Current?.SetReadStrategy(EtabsReadStrategyResolver.ToTelemetryToken(strategy));
        var lengthUnit = source.GetPresentLengthUnit();
        return strategy switch
        {
            EtabsReadStrategy.Targeted => ReadPointsTargeted(source, lengthUnit),
            EtabsReadStrategy.BulkNative => ReadPointsBulkNative(source, lengthUnit),
            EtabsReadStrategy.DatabaseTables => ReadPointsDatabaseTable(source, lengthUnit),
            EtabsReadStrategy.Hybrid => ReadPointsBulkNative(source, lengthUnit),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, null)
        };
    }

    public static List<PointRestraintInfo> ReadRestraints(IEtabsNativeGeometrySource source, EtabsReadStrategy strategy)
    {
        TelemetryContext.Current?.SetReadStrategy(EtabsReadStrategyResolver.ToTelemetryToken(strategy));
        return strategy switch
        {
            EtabsReadStrategy.Targeted => ReadRestraintsTargeted(source),
            EtabsReadStrategy.BulkNative => throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                "ETABS 22.7 PointObj.GetAllPoints does not expose point restraint flags; Strategy B (BulkNative) fails closed instead of substituting empty restraints. Use Hybrid, DatabaseTables, or Targeted."),
            EtabsReadStrategy.DatabaseTables => ReadRestraintsDatabaseTable(source),
            EtabsReadStrategy.Hybrid => ReadRestraintsHybrid(source),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, null)
        };
    }

    public static (List<PointInfo> Points, List<PointRestraintInfo> Restraints) ReadPointsAndRestraints(
        IEtabsNativeGeometrySource source,
        EtabsReadStrategy strategy)
    {
        TelemetryContext.Current?.SetReadStrategy(EtabsReadStrategyResolver.ToTelemetryToken(strategy));
        if (strategy == EtabsReadStrategy.Targeted)
        {
            var lengthUnit = source.GetPresentLengthUnit();
            var pointNames = source.GetPointNames();
            var points = new List<PointInfo>(pointNames.Length);
            var restraints = new List<PointRestraintInfo>();
            foreach (var pointName in pointNames)
            {
                var (x, y, z) = source.GetPointCoordCartesian(pointName);
                var safeName = PreserveRequiredIdentifier("PointObj.GetCoordCartesian", "pointName", pointName);
                points.Add(CreatePointInfo(safeName, x, y, z, lengthUnit, "PointObj.GetCoordCartesian"));
                var restraint = source.GetPointRestraint(pointName);
                if (restraint.Any(value => value))
                {
                    restraints.Add(CreateRestraintInfo(safeName, restraint));
                }
            }

            return (points, restraints);
        }

        var readPoints = ReadPoints(source, strategy);
        var readRestraints = ReadRestraints(source, strategy);
        return (readPoints, readRestraints);
    }

    public static List<FrameInfo> ReadFrames(IEtabsNativeGeometrySource source, EtabsReadStrategy strategy)
    {
        TelemetryContext.Current?.SetReadStrategy(EtabsReadStrategyResolver.ToTelemetryToken(strategy));
        return strategy switch
        {
            EtabsReadStrategy.Targeted => ReadFramesTargeted(source),
            EtabsReadStrategy.BulkNative => ReadFramesBulkNative(source),
            EtabsReadStrategy.DatabaseTables => ReadFramesDatabaseTable(source),
            EtabsReadStrategy.Hybrid => ReadFramesHybrid(source),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, null)
        };
    }

    public static List<AreaInfo> ReadAreas(IEtabsNativeGeometrySource source, EtabsReadStrategy strategy)
    {
        TelemetryContext.Current?.SetReadStrategy(EtabsReadStrategyResolver.ToTelemetryToken(strategy));
        return strategy switch
        {
            EtabsReadStrategy.Targeted => ReadAreasTargeted(source),
            EtabsReadStrategy.BulkNative => ReadAreasBulkNative(source),
            EtabsReadStrategy.DatabaseTables => ReadAreasDatabaseTable(source),
            EtabsReadStrategy.Hybrid => ReadAreasHybrid(source),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, null)
        };
    }

    // -------------------------------------------------------------------------
    // Points
    // -------------------------------------------------------------------------

    private static List<PointInfo> ReadPointsTargeted(IEtabsNativeGeometrySource source, EngineeringUnit lengthUnit)
    {
        var pointNames = source.GetPointNames();
        var points = new List<PointInfo>(pointNames.Length);
        foreach (var pointName in pointNames)
        {
            var (x, y, z) = source.GetPointCoordCartesian(pointName);
            var safeName = PreserveRequiredIdentifier("PointObj.GetCoordCartesian", "pointName", pointName);
            points.Add(CreatePointInfo(safeName, x, y, z, lengthUnit, "PointObj.GetCoordCartesian"));
        }

        return points;
    }

    private static List<PointInfo> ReadPointsBulkNative(IEtabsNativeGeometrySource source, EngineeringUnit lengthUnit)
    {
        var bulk = source.GetAllPoints();
        RequireNonNegativeCount("PointObj.GetAllPoints", bulk.Count);
        if (bulk.Count == 0)
        {
            return [];
        }

        RequireArrayLength("PointObj.GetAllPoints", "MyName", bulk.Names, bulk.Count);
        RequireArrayLength("PointObj.GetAllPoints", "X", bulk.X, bulk.Count);
        RequireArrayLength("PointObj.GetAllPoints", "Y", bulk.Y, bulk.Count);
        RequireArrayLength("PointObj.GetAllPoints", "Z", bulk.Z, bulk.Count);

        var points = new List<PointInfo>(bulk.Count);
        var seen = new HashSet<string>(bulk.Count, StringComparer.Ordinal);
        for (var i = 0; i < bulk.Count; i++)
        {
            var safeName = PreserveRequiredIdentifier("PointObj.GetAllPoints", "MyName", bulk.Names![i]);
            if (!seen.Add(safeName))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"PointObj.GetAllPoints returned duplicate point identifier '{safeName}'.");
            }

            points.Add(CreatePointInfo(safeName, bulk.X![i], bulk.Y![i], bulk.Z![i], lengthUnit, "PointObj.GetAllPoints"));
        }

        return points;
    }

    private static List<PointInfo> ReadPointsDatabaseTable(IEtabsNativeGeometrySource source, EngineeringUnit lengthUnit)
    {
        var raw = source.GetTableForDisplayArray(PointConnectivityTableKey);
        if (raw.ReturnCode == 1 && source.IsTableKnownEmpty(PointConnectivityTableKey))
        {
            return [];
        }

        var table = RequireValidTable(PointConnectivityTableKey, raw);

        if (table.NumberRecords == 0)
        {
            return [];
        }

        var colName = RequireColumn(PointConnectivityTableKey, table.Fields, "UniqueName", "Name", "Joint");
        var colX = RequireColumn(PointConnectivityTableKey, table.Fields, "X", "XorR", "GlobalX");
        var colY = RequireColumn(PointConnectivityTableKey, table.Fields, "Y", "YorT", "GlobalY");
        var colZ = RequireColumn(PointConnectivityTableKey, table.Fields, "Z", "GlobalZ");

        var points = new List<PointInfo>(table.NumberRecords);
        var seen = new HashSet<string>(table.NumberRecords, StringComparer.Ordinal);
        for (var r = 0; r < table.NumberRecords; r++)
        {
            var rowOffset = r * table.ColumnCount;
            var safeName = PreserveRequiredIdentifier(PointConnectivityTableKey, "UniqueName", table.Data[rowOffset + colName]);
            if (!seen.Add(safeName))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Database table '{PointConnectivityTableKey}' returned duplicate point identifier '{safeName}'.");
            }

            var x = ParseRequiredDouble(PointConnectivityTableKey, "X", table.Data[rowOffset + colX]);
            var y = ParseRequiredDouble(PointConnectivityTableKey, "Y", table.Data[rowOffset + colY]);
            var z = ParseRequiredDouble(PointConnectivityTableKey, "Z", table.Data[rowOffset + colZ]);
            points.Add(CreatePointInfo(safeName, x, y, z, lengthUnit, PointConnectivityTableKey));
        }

        return points;
    }

    // -------------------------------------------------------------------------
    // Restraints
    // -------------------------------------------------------------------------

    private static List<PointRestraintInfo> ReadRestraintsTargeted(IEtabsNativeGeometrySource source)
    {
        var pointNames = source.GetPointNames();
        var restraints = new List<PointRestraintInfo>();
        foreach (var pointName in pointNames)
        {
            var safeName = PreserveRequiredIdentifier("PointObj.GetRestraint", "pointName", pointName);
            var restraint = source.GetPointRestraint(pointName);
            if (restraint.Any(value => value))
            {
                restraints.Add(CreateRestraintInfo(safeName, restraint));
            }
        }

        return restraints;
    }

    private static List<PointRestraintInfo> ReadRestraintsDatabaseTable(IEtabsNativeGeometrySource source)
    {
        var raw = source.GetTableForDisplayArray(JointRestraintTableKey);
        if (raw.ReturnCode == 1 && source.IsTableKnownEmpty(JointRestraintTableKey))
        {
            return [];
        }

        var table = RequireValidTable(JointRestraintTableKey, raw);
        return ParseRestraintsTable(table);
    }

    private static List<PointRestraintInfo> ReadRestraintsHybrid(IEtabsNativeGeometrySource source)
    {
        var raw = source.GetTableForDisplayArray(JointRestraintTableKey);
        if (TryValidateTable(raw, out var table) && TryParseRestraintsTable(table, out var parsed))
        {
            return parsed;
        }

        return ReadRestraintsTargeted(source);
    }

    private static List<PointRestraintInfo> ParseRestraintsTable(ValidatedTable table)
    {
        if (table.NumberRecords == 0)
        {
            return [];
        }

        var colName = RequireColumn(JointRestraintTableKey, table.Fields, "UniqueName", "Name", "Joint");
        var colU1 = RequireColumn(JointRestraintTableKey, table.Fields, "UX", "U1");
        var colU2 = RequireColumn(JointRestraintTableKey, table.Fields, "UY", "U2");
        var colU3 = RequireColumn(JointRestraintTableKey, table.Fields, "UZ", "U3");
        var colR1 = RequireColumn(JointRestraintTableKey, table.Fields, "RX", "R1");
        var colR2 = RequireColumn(JointRestraintTableKey, table.Fields, "RY", "R2");
        var colR3 = RequireColumn(JointRestraintTableKey, table.Fields, "RZ", "R3");

        var restraints = new List<PointRestraintInfo>(table.NumberRecords);
        var seen = new HashSet<string>(table.NumberRecords, StringComparer.Ordinal);
        for (var r = 0; r < table.NumberRecords; r++)
        {
            var offset = r * table.ColumnCount;
            var safeName = PreserveRequiredIdentifier(JointRestraintTableKey, "UniqueName", table.Data[offset + colName]);
            if (!seen.Add(safeName))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Database table '{JointRestraintTableKey}' returned duplicate point identifier '{safeName}'.");
            }

            var u1 = ParseRequiredBool(JointRestraintTableKey, "UX", table.Data[offset + colU1]);
            var u2 = ParseRequiredBool(JointRestraintTableKey, "UY", table.Data[offset + colU2]);
            var u3 = ParseRequiredBool(JointRestraintTableKey, "UZ", table.Data[offset + colU3]);
            var r1 = ParseRequiredBool(JointRestraintTableKey, "RX", table.Data[offset + colR1]);
            var r2 = ParseRequiredBool(JointRestraintTableKey, "RY", table.Data[offset + colR2]);
            var r3 = ParseRequiredBool(JointRestraintTableKey, "RZ", table.Data[offset + colR3]);
            if (u1 || u2 || u3 || r1 || r2 || r3)
            {
                restraints.Add(new PointRestraintInfo(safeName, u1, u2, u3, r1, r2, r3));
            }
        }

        return restraints;
    }

    private static bool TryParseRestraintsTable(ValidatedTable table, out List<PointRestraintInfo> restraints)
    {
        try
        {
            restraints = ParseRestraintsTable(table);
            return true;
        }
        catch (EtabsMcpException)
        {
            restraints = [];
            return false;
        }
    }

    // -------------------------------------------------------------------------
    // Frames
    // -------------------------------------------------------------------------

    private static List<FrameInfo> ReadFramesTargeted(IEtabsNativeGeometrySource source)
    {
        var frameNames = source.GetFrameNames();
        var frames = new List<FrameInfo>(frameNames.Length);
        foreach (var frameName in frameNames)
        {
            var (startPoint, endPoint) = source.GetFramePoints(frameName);
            var (section, autoSection) = source.GetFrameSection(frameName);
            frames.Add(new FrameInfo(
                PreserveRequiredIdentifier("FrameObj.GetPoints", "frameName", frameName),
                PreserveRequiredIdentifier("FrameObj.GetPoints", "Point1", startPoint),
                PreserveRequiredIdentifier("FrameObj.GetPoints", "Point2", endPoint),
                ModelTextSanitizer.PreserveIdentifier(section),
                string.IsNullOrWhiteSpace(autoSection) ? null : ModelTextSanitizer.PreserveIdentifier(autoSection)));
        }

        return frames;
    }

    private static List<FrameInfo> ReadFramesBulkNative(IEtabsNativeGeometrySource source)
    {
        var bulk = source.GetAllFrames();
        var validated = ValidateBulkFrames(bulk);
        if (validated.Count == 0)
        {
            return [];
        }

        var autoSelectSections = source.GetAutoSelectFrameSectionNames();
        if (autoSelectSections.Length > 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Model defines {autoSelectSections.Length} Auto Select List frame section(s), which FrameObj.GetAllFrames does not expose. Strategy B (BulkNative) fails closed rather than substituting null AutoSelectSection. Use Hybrid or Targeted.");
        }

        return validated
            .Select(item => new FrameInfo(item.Name, item.Point1, item.Point2, item.Section, null))
            .ToList();
    }

    private static List<FrameInfo> ReadFramesHybrid(IEtabsNativeGeometrySource source)
    {
        var bulk = source.GetAllFrames();
        var validated = ValidateBulkFrames(bulk);
        if (validated.Count == 0)
        {
            return [];
        }

        var autoSelectSections = source.GetAutoSelectFrameSectionNames();
        if (autoSelectSections.Length == 0)
        {
            return validated
                .Select(item => new FrameInfo(item.Name, item.Point1, item.Point2, item.Section, null))
                .ToList();
        }

        // Model has Auto Select List frame sections: supplement ONLY AutoSelectSection.
        // First attempt O(1) DB table lookup ONLY if the table explicitly exposes an AutoSelect column
        // and is complete & consistent with GetAllFrames.PropName.
        if (TryReadFrameSectionTable(source, requireAutoSelectColumn: true, out var sectionMap)
            && IsFrameSectionMapCompleteAndConsistent(validated, sectionMap))
        {
            return validated
                .Select(item => new FrameInfo(
                    item.Name,
                    item.Point1,
                    item.Point2,
                    item.Section,
                    sectionMap[item.Name].AutoSelectSection))
                .ToList();
        }

        // Fallback to targeted FrameObj.GetSection (still eliminates N FrameObj.GetPoints calls)
        // and verify section parity against GetAllFrames (fail closed on mismatch).
        var frames = new List<FrameInfo>(validated.Count);
        foreach (var item in validated)
        {
            var (section, autoSection) = source.GetFrameSection(item.Name);
            var preservedSection = ModelTextSanitizer.PreserveIdentifier(section);
            if (!string.Equals(preservedSection, item.Section, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Frame '{item.Name}' section mismatch between FrameObj.GetAllFrames ('{item.Section}') and FrameObj.GetSection ('{preservedSection}').");
            }

            frames.Add(new FrameInfo(
                item.Name,
                item.Point1,
                item.Point2,
                item.Section,
                string.IsNullOrWhiteSpace(autoSection) ? null : ModelTextSanitizer.PreserveIdentifier(autoSection)));
        }

        return frames;
    }

    private static List<FrameInfo> ReadFramesDatabaseTable(IEtabsNativeGeometrySource source)
    {
        var secRaw = source.GetTableForDisplayArray(FrameSectionAssignmentsTableKey);
        if (secRaw.ReturnCode == 1 && source.IsTableKnownEmpty(FrameSectionAssignmentsTableKey))
        {
            return [];
        }

        var secTable = RequireValidTable(FrameSectionAssignmentsTableKey, secRaw);
        if (secTable.NumberRecords == 0)
        {
            return [];
        }

        var sectionMap = ParseFrameSectionTable(secTable, requireAutoSelectColumn: false);

        // ETABS 22.7 splits frame connectivity across Column/Beam/Brace tables; also support unified mock table.
        var connectivity = new Dictionary<string, (string P1, string P2)>(sectionMap.Count, StringComparer.Ordinal);
        var loadedAnyConnectivityTable = false;

        foreach (var tableKey in new[] { ColumnConnectivityTableKey, BeamConnectivityTableKey, BraceConnectivityTableKey })
        {
            var raw = source.GetTableForDisplayArray(tableKey);
            if (TryValidateTable(raw, out var tbl) && tbl.NumberRecords > 0)
            {
                loadedAnyConnectivityTable = true;
                ParseFrameConnectivityRows(tableKey, tbl, connectivity);
            }
        }

        if (!loadedAnyConnectivityTable)
        {
            var unifiedTable = RequireValidTable(
                FrameConnectivityTableKey,
                source.GetTableForDisplayArray(FrameConnectivityTableKey));
            ParseFrameConnectivityRows(FrameConnectivityTableKey, unifiedTable, connectivity);
        }

        var frames = new List<FrameInfo>(sectionMap.Count);
        foreach (var (safeName, assignment) in sectionMap)
        {
            if (!connectivity.TryGetValue(safeName, out var pts))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Frame '{safeName}' from '{FrameSectionAssignmentsTableKey}' is missing from frame connectivity tables.");
            }

            frames.Add(new FrameInfo(safeName, pts.P1, pts.P2, assignment.Section, assignment.AutoSelectSection));
        }

        return frames;
    }

    private static void ParseFrameConnectivityRows(
        string tableKey,
        ValidatedTable connTable,
        Dictionary<string, (string P1, string P2)> connectivity)
    {
        var colName = RequireColumn(tableKey, connTable.Fields, "UniqueName", "Name", "Frame");
        var colP1 = RequireColumn(tableKey, connTable.Fields, "UniquePtI", "PointI", "StartPoint", "Point1", "JointI");
        var colP2 = RequireColumn(tableKey, connTable.Fields, "UniquePtJ", "PointJ", "EndPoint", "Point2", "JointJ");

        for (var r = 0; r < connTable.NumberRecords; r++)
        {
            var offset = r * connTable.ColumnCount;
            var safeName = PreserveRequiredIdentifier(tableKey, "UniqueName", connTable.Data[offset + colName]);
            var p1 = PreserveRequiredIdentifier(tableKey, "UniquePtI", connTable.Data[offset + colP1]);
            var p2 = PreserveRequiredIdentifier(tableKey, "UniquePtJ", connTable.Data[offset + colP2]);
            if (!connectivity.TryAdd(safeName, (p1, p2)))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Database table '{tableKey}' returned duplicate frame identifier '{safeName}'.");
            }
        }
    }

    private readonly record struct BulkFrameRecord(string Name, string Point1, string Point2, string Section);

    private static List<BulkFrameRecord> ValidateBulkFrames(BulkFramesData bulk)
    {
        RequireNonNegativeCount("FrameObj.GetAllFrames", bulk.Count);
        if (bulk.Count == 0)
        {
            return [];
        }

        RequireArrayLength("FrameObj.GetAllFrames", "MyName", bulk.Names, bulk.Count);
        RequireArrayLength("FrameObj.GetAllFrames", "PropName", bulk.PropNames, bulk.Count);
        RequireArrayLength("FrameObj.GetAllFrames", "PointName1", bulk.PointNames1, bulk.Count);
        RequireArrayLength("FrameObj.GetAllFrames", "PointName2", bulk.PointNames2, bulk.Count);

        var list = new List<BulkFrameRecord>(bulk.Count);
        var seen = new HashSet<string>(bulk.Count, StringComparer.Ordinal);
        for (var i = 0; i < bulk.Count; i++)
        {
            var safeName = PreserveRequiredIdentifier("FrameObj.GetAllFrames", "MyName", bulk.Names![i]);
            if (!seen.Add(safeName))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"FrameObj.GetAllFrames returned duplicate frame identifier '{safeName}'.");
            }

            var p1 = PreserveRequiredIdentifier("FrameObj.GetAllFrames", "PointName1", bulk.PointNames1![i]);
            var p2 = PreserveRequiredIdentifier("FrameObj.GetAllFrames", "PointName2", bulk.PointNames2![i]);
            var prop = ModelTextSanitizer.PreserveIdentifier(bulk.PropNames![i] ?? string.Empty);
            list.Add(new BulkFrameRecord(safeName, p1, p2, prop));
        }

        return list;
    }

    private readonly record struct FrameSectionAssignment(string Section, string? AutoSelectSection);

    private static bool TryReadFrameSectionTable(
        IEtabsNativeGeometrySource source,
        bool requireAutoSelectColumn,
        out Dictionary<string, FrameSectionAssignment> map)
    {
        var raw = source.GetTableForDisplayArray(FrameSectionAssignmentsTableKey);
        if (!TryValidateTable(raw, out var table))
        {
            map = [];
            return false;
        }

        try
        {
            map = ParseFrameSectionTable(table, requireAutoSelectColumn);
            return true;
        }
        catch (EtabsMcpException)
        {
            map = [];
            return false;
        }
    }

    private static Dictionary<string, FrameSectionAssignment> ParseFrameSectionTable(
        ValidatedTable table,
        bool requireAutoSelectColumn)
    {
        var map = new Dictionary<string, FrameSectionAssignment>(table.NumberRecords, StringComparer.Ordinal);
        if (table.NumberRecords == 0)
        {
            return map;
        }

        var colName = RequireColumn(FrameSectionAssignmentsTableKey, table.Fields, "UniqueName", "Name", "Frame");
        var colSection = RequireColumn(FrameSectionAssignmentsTableKey, table.Fields, "SectProp", "SectionProperty", "AnalSect", "Section", "PropName");
        var colAuto = requireAutoSelectColumn
            ? RequireColumn(FrameSectionAssignmentsTableKey, table.Fields, "AutoSelect", "AutoSelectList", "SAuto")
            : TryFindColumn(table.Fields, "AutoSelect", "AutoSelectList", "SAuto");

        for (var r = 0; r < table.NumberRecords; r++)
        {
            var offset = r * table.ColumnCount;
            var safeName = PreserveRequiredIdentifier(FrameSectionAssignmentsTableKey, "UniqueName", table.Data[offset + colName]);
            var section = ModelTextSanitizer.PreserveIdentifier(table.Data[offset + colSection] ?? string.Empty);
            string? auto = null;
            if (colAuto >= 0)
            {
                var rawAuto = table.Data[offset + colAuto];
                var trimmedAuto = rawAuto?.Trim();
                if (!string.IsNullOrEmpty(trimmedAuto)
                    && !string.Equals(trimmedAuto, "None", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(trimmedAuto, "N/A", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(trimmedAuto, "N.A.", StringComparison.OrdinalIgnoreCase))
                {
                    auto = ModelTextSanitizer.PreserveIdentifier(rawAuto!);
                }
            }

            if (!map.TryAdd(safeName, new FrameSectionAssignment(section, auto)))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Database table '{FrameSectionAssignmentsTableKey}' returned duplicate frame identifier '{safeName}'.");
            }
        }

        return map;
    }

    private static bool IsFrameSectionMapCompleteAndConsistent(
        List<BulkFrameRecord> frames,
        Dictionary<string, FrameSectionAssignment> sectionMap)
    {
        foreach (var frame in frames)
        {
            if (!sectionMap.TryGetValue(frame.Name, out var assignment))
            {
                return false;
            }

            if (!string.Equals(assignment.Section, frame.Section, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    // -------------------------------------------------------------------------
    // Areas
    // -------------------------------------------------------------------------

    private static List<AreaInfo> ReadAreasTargeted(IEtabsNativeGeometrySource source)
    {
        var areaNames = source.GetAreaNames();
        var areas = new List<AreaInfo>(areaNames.Length);
        foreach (var areaName in areaNames)
        {
            var pointNames = source.GetAreaPoints(areaName);
            var property = source.GetAreaProperty(areaName);
            var (label, story) = source.GetAreaLabelFromName(areaName);
            areas.Add(new AreaInfo(
                PreserveRequiredIdentifier("AreaObj.GetPoints", "areaName", areaName),
                pointNames.Select(ModelTextSanitizer.PreserveIdentifier).ToArray(),
                ModelTextSanitizer.PreserveIdentifier(property),
                ModelTextSanitizer.PreserveIdentifier(label),
                ModelTextSanitizer.PreserveIdentifier(story)));
        }

        return areas;
    }

    private static List<AreaInfo> ReadAreasBulkNative(IEtabsNativeGeometrySource source)
    {
        var bulk = source.GetAllAreas();
        var unpacked = ValidateAndUnpackBulkAreas(bulk);
        if (unpacked.Count == 0)
        {
            return [];
        }

        throw new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            $"ETABS 22.7 AreaObj.GetAllAreas does not expose assigned area section Property for {unpacked.Count} area(s). Strategy B (BulkNative) fails closed instead of substituting empty Property. Use Hybrid, DatabaseTables, or Targeted.");
    }

    private static List<AreaInfo> ReadAreasHybrid(IEtabsNativeGeometrySource source)
    {
        var bulk = source.GetAllAreas();
        var unpacked = ValidateAndUnpackBulkAreas(bulk);
        if (unpacked.Count == 0)
        {
            return [];
        }

        var labelData = source.GetAreaLabelNameList();
        var labelMap = BuildLabelMap("AreaObj.GetLabelNameList", labelData);

        // Try O(1) DB table lookup for area section property; supplement any missing area via targeted AreaObj.GetProperty.
        TryReadAreaPropertyTable(source, out var propertyMap);

        var areas = new List<AreaInfo>(unpacked.Count);
        foreach (var item in unpacked)
        {
            if (!labelMap.TryGetValue(item.Name, out var labelStory))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area '{item.Name}' returned by AreaObj.GetAllAreas is missing from AreaObj.GetLabelNameList.");
            }

            var property = propertyMap.TryGetValue(item.Name, out var tableProp)
                ? tableProp
                : ModelTextSanitizer.PreserveIdentifier(source.GetAreaProperty(item.Name));

            areas.Add(new AreaInfo(item.Name, item.PointNames, property, labelStory.Label, labelStory.Story));
        }

        return areas;
    }

    private static List<AreaInfo> ReadAreasDatabaseTable(IEtabsNativeGeometrySource source)
    {
        var propRaw = source.GetTableForDisplayArray(AreaSectionAssignmentsTableKey);
        if (propRaw.ReturnCode == 1 && source.IsTableKnownEmpty(AreaSectionAssignmentsTableKey))
        {
            return [];
        }

        var propTable = RequireValidTable(AreaSectionAssignmentsTableKey, propRaw);
        if (propTable.NumberRecords == 0)
        {
            return [];
        }

        var propMap = ParseAreaPropertyTable(propTable);
        var labelColInProp = TryFindColumn(propTable.Fields, "Label");
        var storyColInProp = TryFindColumn(propTable.Fields, "Story");
        var nameColInProp = RequireColumn(AreaSectionAssignmentsTableKey, propTable.Fields, "UniqueName", "Name", "Area");
        var propMeta = new Dictionary<string, (string Label, string Story)>(propTable.NumberRecords, StringComparer.Ordinal);
        if (labelColInProp >= 0 && storyColInProp >= 0)
        {
            for (var r = 0; r < propTable.NumberRecords; r++)
            {
                var offset = r * propTable.ColumnCount;
                var safeName = PreserveRequiredIdentifier(AreaSectionAssignmentsTableKey, "UniqueName", propTable.Data[offset + nameColInProp]);
                propMeta[safeName] = (
                    ModelTextSanitizer.PreserveIdentifier(propTable.Data[offset + labelColInProp] ?? string.Empty),
                    ModelTextSanitizer.PreserveIdentifier(propTable.Data[offset + storyColInProp] ?? string.Empty));
            }
        }

        var connectivity = new Dictionary<string, (string[] Points, string? Label, string? Story)>(propMap.Count, StringComparer.Ordinal);
        var loadedAny = false;
        foreach (var tableKey in new[] { FloorConnectivityTableKey, WallConnectivityTableKey })
        {
            var raw = source.GetTableForDisplayArray(tableKey);
            if (TryValidateTable(raw, out var tbl) && tbl.NumberRecords > 0)
            {
                loadedAny = true;
                ParseAreaConnectivityRows(tableKey, tbl, connectivity);
            }
        }

        if (!loadedAny)
        {
            var unified = RequireValidTable(
                AreaConnectivityTableKey,
                source.GetTableForDisplayArray(AreaConnectivityTableKey));
            ParseAreaConnectivityRows(AreaConnectivityTableKey, unified, connectivity);
        }

        var areas = new List<AreaInfo>(propMap.Count);
        foreach (var (safeName, property) in propMap)
        {
            if (!connectivity.TryGetValue(safeName, out var conn))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area '{safeName}' from '{AreaSectionAssignmentsTableKey}' is missing from area connectivity tables.");
            }

            var label = conn.Label ?? (propMeta.TryGetValue(safeName, out var metaL) ? metaL.Label : null);
            var story = conn.Story ?? (propMeta.TryGetValue(safeName, out var metaS) ? metaS.Story : null);
            if (label is null || story is null)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area '{safeName}' is missing Label or Story across area database tables.");
            }

            areas.Add(new AreaInfo(safeName, conn.Points, property, label, story));
        }

        return areas;
    }

    private static void ParseAreaConnectivityRows(
        string tableKey,
        ValidatedTable connTable,
        Dictionary<string, (string[] Points, string? Label, string? Story)> connectivity)
    {
        var colName = RequireColumn(tableKey, connTable.Fields, "UniqueName", "Name", "Area");
        var colLabel = TryFindColumn(connTable.Fields, "Label");
        var colStory = TryFindColumn(connTable.Fields, "Story");
        var colPts = TryFindColumn(connTable.Fields, "UniquePtList", "PointNames", "Points");

        var ptCols = new List<int>();
        if (colPts < 0)
        {
            for (var p = 1; p <= 8; p++)
            {
                var idx = TryFindColumn(connTable.Fields, $"UniquePt{p}", $"Point{p}", $"Joint{p}");
                if (idx >= 0)
                {
                    ptCols.Add(idx);
                }
            }

            if (ptCols.Count < 3)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Database table '{tableKey}' is missing boundary point columns.");
            }
        }

        for (var r = 0; r < connTable.NumberRecords; r++)
        {
            var offset = r * connTable.ColumnCount;
            var safeName = PreserveRequiredIdentifier(tableKey, "UniqueName", connTable.Data[offset + colName]);

            string[] points;
            if (colPts >= 0)
            {
                var rawList = connTable.Data[offset + colPts] ?? string.Empty;
                points = rawList.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(ModelTextSanitizer.PreserveIdentifier)
                    .ToArray();
            }
            else
            {
                points = ptCols
                    .Select(idx => connTable.Data[offset + idx])
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => ModelTextSanitizer.PreserveIdentifier(value!))
                    .ToArray();
            }

            if (points.Length == 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area '{safeName}' in '{tableKey}' has no boundary points.");
            }

            var label = colLabel >= 0 ? ModelTextSanitizer.PreserveIdentifier(connTable.Data[offset + colLabel] ?? string.Empty) : null;
            var story = colStory >= 0 ? ModelTextSanitizer.PreserveIdentifier(connTable.Data[offset + colStory] ?? string.Empty) : null;
            if (!connectivity.TryAdd(safeName, (points, label, story)))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Database table '{tableKey}' returned duplicate area identifier '{safeName}'.");
            }
        }
    }

    private readonly record struct BulkAreaRecord(string Name, string[] PointNames);

    private static List<BulkAreaRecord> ValidateAndUnpackBulkAreas(BulkAreasData bulk)
    {
        RequireNonNegativeCount("AreaObj.GetAllAreas", bulk.Count);
        RequireNonNegativeCount("AreaObj.GetAllAreas (NumberBoundaryPts)", bulk.NumberBoundaryPts);

        if (bulk.Count == 0)
        {
            if (bulk.NumberBoundaryPts != 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"AreaObj.GetAllAreas returned 0 areas but {bulk.NumberBoundaryPts} boundary points.");
            }

            return [];
        }

        RequireArrayLength("AreaObj.GetAllAreas", "MyName", bulk.Names, bulk.Count);
        RequireArrayLength("AreaObj.GetAllAreas", "PointDelimiter", bulk.PointDelimiters, bulk.Count);
        RequireArrayLength("AreaObj.GetAllAreas", "PointNames", bulk.PointNames, bulk.NumberBoundaryPts);

        var result = new List<BulkAreaRecord>(bulk.Count);
        var seen = new HashSet<string>(bulk.Count, StringComparer.Ordinal);
        var start = 0;

        for (var i = 0; i < bulk.Count; i++)
        {
            var safeName = PreserveRequiredIdentifier("AreaObj.GetAllAreas", "MyName", bulk.Names![i]);
            if (!seen.Add(safeName))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"AreaObj.GetAllAreas returned duplicate area identifier '{safeName}'.");
            }

            var endInclusive = bulk.PointDelimiters![i];
            if (endInclusive < start || endInclusive >= bulk.NumberBoundaryPts)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"AreaObj.GetAllAreas returned invalid PointDelimiter[{i}]={endInclusive} (expected range [{start}, {bulk.NumberBoundaryPts - 1}]).");
            }

            var ptCount = endInclusive - start + 1;
            var areaPoints = new string[ptCount];
            for (var p = 0; p < ptCount; p++)
            {
                areaPoints[p] = PreserveRequiredIdentifier("AreaObj.GetAllAreas", "PointNames", bulk.PointNames![start + p]);
            }

            result.Add(new BulkAreaRecord(safeName, areaPoints));
            start = endInclusive + 1;
        }

        if (start != bulk.NumberBoundaryPts)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"AreaObj.GetAllAreas PointDelimiter did not consume all boundary points (consumed {start} of {bulk.NumberBoundaryPts}).");
        }

        return result;
    }

    private static Dictionary<string, (string Label, string Story)> BuildLabelMap(string function, BulkLabelNamesData data)
    {
        RequireNonNegativeCount(function, data.Count);
        var map = new Dictionary<string, (string Label, string Story)>(data.Count, StringComparer.Ordinal);
        if (data.Count == 0)
        {
            return map;
        }

        RequireArrayLength(function, "MyName", data.Names, data.Count);
        RequireArrayLength(function, "MyLabel", data.Labels, data.Count);
        RequireArrayLength(function, "MyStory", data.Stories, data.Count);

        for (var i = 0; i < data.Count; i++)
        {
            var safeName = PreserveRequiredIdentifier(function, "MyName", data.Names![i]);
            var label = ModelTextSanitizer.PreserveIdentifier(data.Labels![i] ?? string.Empty);
            var story = ModelTextSanitizer.PreserveIdentifier(data.Stories![i] ?? string.Empty);
            if (!map.TryAdd(safeName, (label, story)))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"{function} returned duplicate identifier '{safeName}'.");
            }
        }

        return map;
    }

    private static bool TryReadAreaPropertyTable(
        IEtabsNativeGeometrySource source,
        out Dictionary<string, string> propertyMap)
    {
        var raw = source.GetTableForDisplayArray(AreaSectionAssignmentsTableKey);
        if (!TryValidateTable(raw, out var table))
        {
            propertyMap = [];
            return false;
        }

        try
        {
            propertyMap = ParseAreaPropertyTable(table);
            return true;
        }
        catch (EtabsMcpException)
        {
            propertyMap = [];
            return false;
        }
    }

    private static Dictionary<string, string> ParseAreaPropertyTable(ValidatedTable table)
    {
        var map = new Dictionary<string, string>(table.NumberRecords, StringComparer.Ordinal);
        if (table.NumberRecords == 0)
        {
            return map;
        }

        var colName = RequireColumn(AreaSectionAssignmentsTableKey, table.Fields, "UniqueName", "Name", "Area");
        var colProp = RequireColumn(AreaSectionAssignmentsTableKey, table.Fields, "SectProp", "SectionProperty", "Section", "PropName", "Property");

        for (var r = 0; r < table.NumberRecords; r++)
        {
            var offset = r * table.ColumnCount;
            var safeName = PreserveRequiredIdentifier(AreaSectionAssignmentsTableKey, "UniqueName", table.Data[offset + colName]);
            var prop = ModelTextSanitizer.PreserveIdentifier(table.Data[offset + colProp] ?? string.Empty);
            if (!map.TryAdd(safeName, prop))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Database table '{AreaSectionAssignmentsTableKey}' returned duplicate area identifier '{safeName}'.");
            }
        }

        return map;
    }

    // -------------------------------------------------------------------------
    // Shared Fail-Closed Validation Helpers
    // -------------------------------------------------------------------------

    private readonly record struct ValidatedTable(string[] Fields, int NumberRecords, string[] Data)
    {
        public int ColumnCount => Fields.Length;
    }

    private static ValidatedTable RequireValidTable(string tableKey, DatabaseTableData raw)
    {
        if (raw.ReturnCode != 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"DatabaseTables.GetTableForDisplayArray('{tableKey}') failed with return code {raw.ReturnCode}.");
        }

        if (!TryValidateTable(raw, out var validated))
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"DatabaseTables.GetTableForDisplayArray('{tableKey}') returned malformed or unaligned table data.");
        }

        return validated;
    }

    private static bool TryValidateTable(DatabaseTableData raw, out ValidatedTable validated)
    {
        validated = default;
        if (raw.ReturnCode != 0 || raw.NumberRecords < 0)
        {
            return false;
        }

        if (raw.NumberRecords == 0)
        {
            validated = new ValidatedTable(raw.FieldsKeysIncluded ?? [], 0, raw.TableData ?? []);
            return true;
        }

        if (raw.FieldsKeysIncluded is null || raw.FieldsKeysIncluded.Length == 0 || raw.TableData is null)
        {
            return false;
        }

        var expectedCells = (long)raw.NumberRecords * raw.FieldsKeysIncluded.Length;
        if (raw.TableData.Length != expectedCells)
        {
            return false;
        }

        validated = new ValidatedTable(raw.FieldsKeysIncluded, raw.NumberRecords, raw.TableData);
        return true;
    }

    private static int RequireColumn(string tableKey, string[] fields, params string[] candidates)
    {
        var index = TryFindColumn(fields, candidates);
        if (index < 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Database table '{tableKey}' is missing required column (expected one of: {string.Join(", ", candidates)}).");
        }

        return index;
    }

    private static int TryFindColumn(string[] fields, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            var normalizedCandidate = NormalizeFieldKey(candidate);
            for (var i = 0; i < fields.Length; i++)
            {
                if (string.Equals(NormalizeFieldKey(fields[i]), normalizedCandidate, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static string NormalizeFieldKey(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal);

    private static PointInfo CreatePointInfo(
        string safeName,
        double x,
        double y,
        double z,
        EngineeringUnit lengthUnit,
        string sourceName)
    {
        RequireFinite(sourceName, "X", x);
        RequireFinite(sourceName, "Y", y);
        RequireFinite(sourceName, "Z", z);
        return new PointInfo(
            safeName,
            UnitConverter.ToCanonical(new Quantity(x, lengthUnit)),
            UnitConverter.ToCanonical(new Quantity(y, lengthUnit)),
            UnitConverter.ToCanonical(new Quantity(z, lengthUnit)));
    }

    private static PointRestraintInfo CreateRestraintInfo(string safeName, bool[] restraint) => new(
        safeName,
        restraint.ElementAtOrDefault(0),
        restraint.ElementAtOrDefault(1),
        restraint.ElementAtOrDefault(2),
        restraint.ElementAtOrDefault(3),
        restraint.ElementAtOrDefault(4),
        restraint.ElementAtOrDefault(5));

    private static void RequireNonNegativeCount(string function, int count)
    {
        if (count < 0)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"{function} returned negative count {count}.");
        }
    }

    private static void RequireArrayLength(string function, string arrayName, Array? array, int requiredCount)
    {
        if (array is null || array.Length < requiredCount)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"{function} returned misaligned array '{arrayName}' (expected at least {requiredCount}, got {array?.Length ?? 0}).");
        }
    }

    private static string PreserveRequiredIdentifier(string function, string fieldName, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"{function} returned null or blank identifier for '{fieldName}'.");
        }

        return ModelTextSanitizer.PreserveIdentifier(value);
    }

    private static void RequireFinite(string sourceName, string fieldName, double value)
    {
        if (!double.IsFinite(value))
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"{sourceName} returned non-finite numeric value '{value}' for '{fieldName}'.");
        }
    }

    private static double ParseRequiredDouble(string tableKey, string fieldName, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)
            || !double.TryParse(raw.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value))
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Database table '{tableKey}' returned invalid numeric value '{raw}' for '{fieldName}'.");
        }

        return value;
    }

    private static bool ParseRequiredBool(string tableKey, string fieldName, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Database table '{tableKey}' returned blank boolean value for '{fieldName}'.");
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "yes" or "true" or "1" => true,
            "no" or "false" or "0" => false,
            _ => throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Database table '{tableKey}' returned unrecognized boolean token '{raw}' for '{fieldName}'.")
        };
    }
}
