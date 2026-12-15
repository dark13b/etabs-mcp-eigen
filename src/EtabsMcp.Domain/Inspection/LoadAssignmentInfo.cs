namespace EtabsMcp.Domain.Inspection;

public sealed record CanonicalValue(double Value, string Unit);

public sealed record LoadAssignmentInfo(
    string ObjectType,
    string ObjectName,
    string Pattern,
    string LoadType,
    string CoordinateSystem,
    int? Direction,
    IReadOnlyDictionary<string, CanonicalValue> Components,
    double? RelativeStart = null,
    double? RelativeEnd = null,
    CanonicalValue? AbsoluteStart = null,
    CanonicalValue? AbsoluteEnd = null);
