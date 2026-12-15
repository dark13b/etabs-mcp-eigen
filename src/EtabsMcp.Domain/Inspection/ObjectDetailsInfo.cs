using System.Text.Json.Serialization;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.Domain.Inspection;

public sealed record ObjectDetailsInfo(
    string ObjectType,
    string Name,
    string? Label,
    string? Story,
    IReadOnlyList<double> LocalAxesDegrees,
    bool UsesAdvancedLocalAxes,
    string? Diaphragm,
    string? PierLabel,
    string? SpandrelLabel,
    IReadOnlyList<double> Modifiers,
    FrameReleaseInfo? Releases,
    FrameEndOffsetInfo? EndOffsets,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EffectiveFrameStiffnessModifiers? FrameEffectiveModifiers = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EffectiveAreaStiffnessModifiers? AreaEffectiveModifiers = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FrameLocalAxesInfo? FrameLocalAxes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FrameDesignClassificationInfo? FrameDesignClassification = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FrameDistributedLoadItem>? FrameDistributedLoads = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsOpening = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AreaSpringAssignment = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FloorAutoMeshOption? FloorAutoMesh = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WallAutoMeshOption? WallAutoMesh = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PointSpringAssignmentInfo? PointSpringAssignment = null);

public sealed record FrameReleaseInfo(
    IReadOnlyList<bool> Start,
    IReadOnlyList<bool> End,
    IReadOnlyList<double> PartialFixityStart,
    IReadOnlyList<double> PartialFixityEnd);

public sealed record FrameEndOffsetInfo(
    bool IsAutomatic,
    Quantity StartLength,
    Quantity EndLength,
    double RigidZoneFactor);
