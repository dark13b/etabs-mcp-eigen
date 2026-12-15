using ETABSv1;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.Etabs.Gateway;

/// <summary>
/// Direct 1:1 COM wrapper around ETABS 22.7 <see cref="cSapModel"/>.
/// Every method invokes exactly one native ETABS OAPI COM method and increments
/// <see cref="TelemetryScope.RecordNativeOapiCall"/> once (no artificial multipliers).
/// </summary>
internal sealed class SapModelNativeGeometrySource(cSapModel model) : IEtabsNativeGeometrySource
{
    public EngineeringUnit GetPresentLengthUnit()
    {
        var force = eForce.NotApplicable;
        var length = eLength.NotApplicable;
        var temperature = eTemperature.NotApplicable;
        InvokeAndRequireSuccess("GetPresentUnits_2", model.GetPresentUnits_2(ref force, ref length, ref temperature));
        return length switch
        {
            eLength.inch => EngineeringUnit.Inch,
            eLength.ft => EngineeringUnit.Foot,
            eLength.micron => EngineeringUnit.Micron,
            eLength.mm => EngineeringUnit.Millimeter,
            eLength.cm => EngineeringUnit.Centimeter,
            eLength.m => EngineeringUnit.Meter,
            _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS length unit: {length}.")
        };
    }

    public string[] GetPointNames()
    {
        var count = 0;
        string[] names = [];
        InvokeAndRequireSuccess("PointObj.GetNameList", model.PointObj.GetNameList(ref count, ref names));
        return SliceNames("PointObj.GetNameList", count, names);
    }

    public (double X, double Y, double Z) GetPointCoordCartesian(string pointName)
    {
        double x = 0, y = 0, z = 0;
        InvokeAndRequireSuccess(
            "PointObj.GetCoordCartesian",
            model.PointObj.GetCoordCartesian(pointName, ref x, ref y, ref z, "Global"));
        return (x, y, z);
    }

    public bool[] GetPointRestraint(string pointName)
    {
        bool[] restraint = [];
        InvokeAndRequireSuccess(
            "PointObj.GetRestraint",
            model.PointObj.GetRestraint(pointName, ref restraint));
        return restraint ?? [];
    }

    public BulkPointsData GetAllPoints()
    {
        var count = 0;
        string[] names = [];
        double[] x = [], y = [], z = [];
        InvokeAndRequireSuccess(
            "PointObj.GetAllPoints",
            model.PointObj.GetAllPoints(ref count, ref names, ref x, ref y, ref z, "Global"));
        return new BulkPointsData(count, names, x, y, z);
    }

    public string[] GetFrameNames()
    {
        var count = 0;
        string[] names = [];
        InvokeAndRequireSuccess("FrameObj.GetNameList", model.FrameObj.GetNameList(ref count, ref names));
        return SliceNames("FrameObj.GetNameList", count, names);
    }

    public (string Point1, string Point2) GetFramePoints(string frameName)
    {
        var startPoint = string.Empty;
        var endPoint = string.Empty;
        InvokeAndRequireSuccess(
            "FrameObj.GetPoints",
            model.FrameObj.GetPoints(frameName, ref startPoint, ref endPoint));
        return (startPoint, endPoint);
    }

    public (string PropName, string AutoSelectSection) GetFrameSection(string frameName)
    {
        var section = string.Empty;
        var autoSection = string.Empty;
        InvokeAndRequireSuccess(
            "FrameObj.GetSection",
            model.FrameObj.GetSection(frameName, ref section, ref autoSection));
        return (section, autoSection);
    }

    public BulkFramesData GetAllFrames()
    {
        var count = 0;
        string[] names = [], propNames = [], storyNames = [], pointNames1 = [], pointNames2 = [];
        double[] p1x = [], p1y = [], p1z = [], p2x = [], p2y = [], p2z = [];
        double[] angle = [], off1x = [], off2x = [], off1y = [], off2y = [], off1z = [], off2z = [];
        int[] cardinalPoint = [];
        InvokeAndRequireSuccess(
            "FrameObj.GetAllFrames",
            model.FrameObj.GetAllFrames(
                ref count,
                ref names,
                ref propNames,
                ref storyNames,
                ref pointNames1,
                ref pointNames2,
                ref p1x,
                ref p1y,
                ref p1z,
                ref p2x,
                ref p2y,
                ref p2z,
                ref angle,
                ref off1x,
                ref off2x,
                ref off1y,
                ref off2y,
                ref off1z,
                ref off2z,
                ref cardinalPoint,
                "Global"));
        return new BulkFramesData(
            count, names, propNames, storyNames, pointNames1, pointNames2,
            p1x, p1y, p1z, p2x, p2y, p2z, angle,
            off1x, off2x, off1y, off2y, off1z, off2z, cardinalPoint);
    }

    public string[] GetAutoSelectFrameSectionNames()
    {
        var count = 0;
        string[] names = [];
        InvokeAndRequireSuccess(
            "PropFrame.GetNameList",
            model.PropFrame.GetNameList(ref count, ref names, eFramePropType.Auto));
        return SliceNames("PropFrame.GetNameList", count, names);
    }

    public string[] GetAreaNames()
    {
        var count = 0;
        string[] names = [];
        InvokeAndRequireSuccess("AreaObj.GetNameList", model.AreaObj.GetNameList(ref count, ref names));
        return SliceNames("AreaObj.GetNameList", count, names);
    }

    public string[] GetAreaPoints(string areaName)
    {
        var count = 0;
        string[] pointNames = [];
        InvokeAndRequireSuccess("AreaObj.GetPoints", model.AreaObj.GetPoints(areaName, ref count, ref pointNames));
        return SliceNames("AreaObj.GetPoints", count, pointNames);
    }

    public string GetAreaProperty(string areaName)
    {
        var property = string.Empty;
        InvokeAndRequireSuccess("AreaObj.GetProperty", model.AreaObj.GetProperty(areaName, ref property));
        return property;
    }

    public (string Label, string Story) GetAreaLabelFromName(string areaName)
    {
        var label = string.Empty;
        var story = string.Empty;
        InvokeAndRequireSuccess("AreaObj.GetLabelFromName", model.AreaObj.GetLabelFromName(areaName, ref label, ref story));
        return (label, story);
    }

    public BulkAreasData GetAllAreas()
    {
        var count = 0;
        string[] names = [];
        eAreaDesignOrientation[] orientations = [];
        var numberBoundaryPts = 0;
        int[] pointDelimiter = [];
        string[] pointNames = [];
        double[] pointX = [], pointY = [], pointZ = [];
        InvokeAndRequireSuccess(
            "AreaObj.GetAllAreas",
            model.AreaObj.GetAllAreas(
                ref count,
                ref names,
                ref orientations,
                ref numberBoundaryPts,
                ref pointDelimiter,
                ref pointNames,
                ref pointX,
                ref pointY,
                ref pointZ));
        return new BulkAreasData(count, names, numberBoundaryPts, pointDelimiter, pointNames, pointX, pointY, pointZ);
    }

    public BulkLabelNamesData GetAreaLabelNameList()
    {
        var count = 0;
        string[] names = [], labels = [], stories = [];
        InvokeAndRequireSuccess(
            "AreaObj.GetLabelNameList",
            model.AreaObj.GetLabelNameList(ref count, ref names, ref labels, ref stories));
        return new BulkLabelNamesData(count, names, labels, stories);
    }

    public DatabaseTableData GetTableForDisplayArray(string tableKey, string[]? fieldKeyList = null, string groupName = "")
    {
        var requestedFields = fieldKeyList ?? [];
        var tableVersion = 0;
        string[] fieldsIncluded = [];
        var numberRecords = 0;
        string[] tableData = [];
        TelemetryContext.Current?.RecordNativeOapiCall();
        var returnCode = model.DatabaseTables.GetTableForDisplayArray(
            tableKey,
            ref requestedFields,
            groupName,
            ref tableVersion,
            ref fieldsIncluded,
            ref numberRecords,
            ref tableData);
        return new DatabaseTableData(returnCode, tableVersion, fieldsIncluded, numberRecords, tableData);
    }

    public bool IsTableKnownEmpty(string tableKey)
    {
        var numTables = 0;
        string[] keys = [], names = [];
        int[] importTypes = [];
        bool[] isEmpty = [];
        TelemetryContext.Current?.RecordNativeOapiCall();
        var rc = model.DatabaseTables.GetAllTables(ref numTables, ref keys, ref names, ref importTypes, ref isEmpty);
        if (rc != 0 || keys is null || isEmpty is null)
        {
            return false;
        }

        var count = Math.Min(numTables, Math.Min(keys.Length, isEmpty.Length));
        for (var i = 0; i < count; i++)
        {
            if (string.Equals(keys[i], tableKey, StringComparison.OrdinalIgnoreCase))
            {
                return isEmpty[i];
            }
        }

        return false;
    }

    private static void InvokeAndRequireSuccess(string function, int returnCode)
    {
        TelemetryContext.Current?.RecordNativeOapiCall();
        if (returnCode != 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"ETABS function {function} failed with return code {returnCode}.");
        }
    }

    private static string[] SliceNames(string function, int count, string[]? names)
    {
        if (count < 0)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"ETABS function {function} returned negative count {count}.");
        }

        if (count == 0)
        {
            return [];
        }

        if (names is null || names.Length < count)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"ETABS function {function} returned truncated name array (expected {count}, got {names?.Length ?? 0}).");
        }

        return names.Take(count).ToArray();
    }
}
