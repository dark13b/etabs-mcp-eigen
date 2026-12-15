using EtabsMcp.Domain.Units;

namespace EtabsMcp.Etabs.Gateway;

internal sealed record BulkPointsData(
    int Count,
    string[]? Names,
    double[]? X,
    double[]? Y,
    double[]? Z);

internal sealed record BulkFramesData(
    int Count,
    string[]? Names,
    string[]? PropNames,
    string[]? StoryNames,
    string[]? PointNames1,
    string[]? PointNames2,
    double[]? Point1X,
    double[]? Point1Y,
    double[]? Point1Z,
    double[]? Point2X,
    double[]? Point2Y,
    double[]? Point2Z,
    double[]? Angles,
    double[]? Offset1X,
    double[]? Offset2X,
    double[]? Offset1Y,
    double[]? Offset2Y,
    double[]? Offset1Z,
    double[]? Offset2Z,
    int[]? CardinalPoints);

internal sealed record BulkAreasData(
    int Count,
    string[]? Names,
    int NumberBoundaryPts,
    int[]? PointDelimiters,
    string[]? PointNames,
    double[]? PointX,
    double[]? PointY,
    double[]? PointZ);

internal sealed record BulkLabelNamesData(
    int Count,
    string[]? Names,
    string[]? Labels,
    string[]? Stories);

internal sealed record DatabaseTableData(
    int ReturnCode,
    int TableVersion,
    string[]? FieldsKeysIncluded,
    int NumberRecords,
    string[]? TableData);

/// <summary>
/// Thin internal abstraction over ETABS 22.7 native OAPI geometry and database-table methods.
/// Allows <see cref="BulkGeometryReader"/> to be exhaustively unit-tested against deterministic
/// mocks for all 4 read strategies (Targeted, BulkNative, DatabaseTables, Hybrid) and fail-closed
/// error paths without launching live ETABS.
/// </summary>
internal interface IEtabsNativeGeometrySource
{
    EngineeringUnit GetPresentLengthUnit();

    // PointObj
    string[] GetPointNames();
    (double X, double Y, double Z) GetPointCoordCartesian(string pointName);
    bool[] GetPointRestraint(string pointName);
    BulkPointsData GetAllPoints();

    // FrameObj & PropFrame
    string[] GetFrameNames();
    (string Point1, string Point2) GetFramePoints(string frameName);
    (string PropName, string AutoSelectSection) GetFrameSection(string frameName);
    BulkFramesData GetAllFrames();
    string[] GetAutoSelectFrameSectionNames();

    // AreaObj
    string[] GetAreaNames();
    string[] GetAreaPoints(string areaName);
    string GetAreaProperty(string areaName);
    (string Label, string Story) GetAreaLabelFromName(string areaName);
    BulkAreasData GetAllAreas();
    BulkLabelNamesData GetAreaLabelNameList();

    // DatabaseTables
    DatabaseTableData GetTableForDisplayArray(string tableKey, string[]? fieldKeyList = null, string groupName = "");
    bool IsTableKnownEmpty(string tableKey) => false;
}
