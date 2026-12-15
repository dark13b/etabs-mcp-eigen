using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Domain.Editing;

/// <summary>
/// Nonlinear behavior along local axis 3 (normal to area) for area soil springs.
/// Matches ETABS 22.7 OAPI <c>cPropAreaSpring.SetAreaSpringProp</c> <c>NonlinearOption3</c> codes
/// and the <c>NonlinOpt3</c> column in <c>"Spring Property Definitions - Area Springs"</c>.
/// </summary>
public enum AreaSpringNonlinearOption
{
    None = 0,
    CompressionOnly = 1,
    TensionOnly = 2
}

/// <summary>
/// Classification of an ETABS area section property.
/// </summary>
public enum AreaSectionKind
{
    Unknown = 0,
    Slab = 1,
    Wall = 2,
    Deck = 3
}

/// <summary>
/// Request to create or update an area spring property (<c>cPropAreaSpring</c>).
/// Subgrade moduli <see cref="U1KnPerM3"/>, <see cref="U2KnPerM3"/>, and <see cref="U3KnPerM3"/>
/// are in canonical SI units (<c>kN/m3</c>, i.e. Force / Length^3).
/// </summary>
public sealed record AreaSpringPropertyRequest(
    string Name,
    double U1KnPerM3,
    double U2KnPerM3,
    double U3KnPerM3,
    AreaSpringNonlinearOption NonlinearOption3 = AreaSpringNonlinearOption.None,
    int SpringOption = 1,
    string SoilProfile = "",
    double EndLengthRatio = 0,
    double Period = 0,
    int Color = 0,
    string Notes = "");

/// <summary>
/// Canonical inspection record for an ETABS area spring property (<c>cPropAreaSpring</c>).
/// </summary>
public sealed record AreaSpringPropertyInfo(
    string Name,
    CanonicalValue U1,
    CanonicalValue U2,
    CanonicalValue U3,
    AreaSpringNonlinearOption NonlinearOption3,
    int SpringOption,
    string? SoilProfile,
    double EndLengthRatio,
    double Period,
    int Color,
    string? Notes,
    bool NonlinearOptionVerifiedByTable);

/// <summary>
/// Area spring assignment on an ETABS area object (<c>cAreaObj</c>).
/// </summary>
public sealed record AreaSpringAssignmentInfo(
    string AreaName,
    string? SpringPropertyName);

/// <summary>
/// Request to create or update a 6-DOF point spring property (<c>cPropPointSpring</c>).
/// Translational stiffnesses are in canonical <c>kN/m</c> (Force / Length) and rotational
/// stiffnesses are in canonical <c>kN-m/rad</c> (Force * Length / rad).
/// </summary>
public sealed record PointSpringPropertyRequest(
    string Name,
    double UxKnPerM,
    double UyKnPerM,
    double UzKnPerM,
    double RxKnMPerRad = 0,
    double RyKnMPerRad = 0,
    double RzKnMPerRad = 0,
    string CoordinateSystem = "Global",
    int SpringOption = 1,
    string SoilProfile = "",
    string Footing = "",
    double Period = 0,
    int Color = 0,
    string Notes = "");

/// <summary>
/// Canonical inspection record for an ETABS point spring property (<c>cPropPointSpring</c>).
/// </summary>
public sealed record PointSpringPropertyInfo(
    string Name,
    int SpringOption,
    CanonicalValue Ux,
    CanonicalValue Uy,
    CanonicalValue Uz,
    CanonicalValue Rx,
    CanonicalValue Ry,
    CanonicalValue Rz,
    string CoordinateSystem,
    string? SoilProfile,
    string? Footing,
    double Period,
    int Color,
    string? Notes,
    string? NonlinearOption = null);

/// <summary>
/// Request to assign direct 6-DOF uncoupled springs to a point object (<c>cPointObj.SetSpring</c>).
/// Translational stiffnesses are in canonical <c>kN/m</c>; rotational stiffnesses are in <c>kN-m/rad</c>.
/// </summary>
public sealed record DirectPointSpringRequest(
    string PointName,
    double U1KnPerM,
    double U2KnPerM,
    double U3KnPerM,
    double R1KnMPerRad = 0,
    double R2KnMPerRad = 0,
    double R3KnMPerRad = 0,
    bool IsLocalCoordinateSystem = true,
    bool Replace = true);

/// <summary>
/// Combined point spring assignment record (named spring property and/or direct 6-DOF stiffnesses).
/// </summary>
public sealed record PointSpringAssignmentInfo(
    string PointName,
    string? SpringPropertyName,
    CanonicalValue? U1,
    CanonicalValue? U2,
    CanonicalValue? U3,
    CanonicalValue? R1,
    CanonicalValue? R2,
    CanonicalValue? R3,
    bool IsCoupled);

/// <summary>
/// Floor auto-mesh assignment row backed by DatabaseTables key
/// <c>"Area Assignments - Floor Auto Mesh Options"</c>.
/// </summary>
public sealed record FloorAutoMeshOption(
    string UniqueName,
    string MeshOption,
    int? N1 = null,
    int? N2 = null,
    bool? AtBeams = null,
    bool? AtWalls = null,
    bool? AtGrids = null,
    bool? Submesh = null,
    double? SubmeshSizeMeters = null,
    bool? Restraints = null,
    string? Story = null,
    string? Label = null);

/// <summary>
/// Wall auto-mesh assignment row backed by DatabaseTables key
/// <c>"Area Assignments - Wall Auto Mesh Options"</c>.
/// </summary>
public sealed record WallAutoMeshOption(
    string UniqueName,
    string MeshOption,
    int? Nv = null,
    int? Nh = null,
    bool? Restraints = null,
    string? Story = null,
    string? Label = null);

/// <summary>
/// Global automatic floor mesh settings backed by DatabaseTables key
/// <c>"Analysis Options - Automatic Mesh Settings for Floors"</c>.
/// </summary>
public sealed record GlobalFloorAutoMeshSettings(
    string MeshOption,
    bool Localized,
    bool MergeJoints,
    double MaxMeshSizeMeters);

/// <summary>
/// Diagnostics returned by <c>cDatabaseTables.ApplyEditedTables</c>.
/// </summary>
public sealed record DatabaseTableApplyResult(
    int NumFatalErrors,
    int NumErrorMessages,
    int NumWarningMessages,
    int NumInfoMessages,
    string ImportLog);

/// <summary>
/// 3D Cartesian coordinate in canonical meters.
/// </summary>
public sealed record Point3D(double X, double Y, double Z);

/// <summary>
/// Result of validating a 3D planar opening polygon.
/// </summary>
public sealed record PolygonGeometryValidation(
    bool IsValid,
    double AreaSquareMeters,
    bool IsCounterClockwise,
    bool IsPlanar,
    string? FailureReason = null);

/// <summary>
/// Inspection record for an ETABS area opening (<c>cAreaObj.GetOpening</c>).
/// </summary>
public sealed record AreaOpeningInfo(
    string AreaName,
    bool IsOpening,
    string PropertyName,
    IReadOnlyList<string> PointNames,
    IReadOnlyList<Point3D> Vertices,
    CanonicalValue NetArea,
    bool IsCounterClockwise);

/// <summary>
/// Request to create a planar opening by 3D vertex coordinates (canonical meters).
/// </summary>
public sealed record CreateOpeningByCoordsRequest(
    IReadOnlyList<Point3D> Vertices,
    string UserName = "",
    string CoordinateSystem = "Global",
    bool EnforceCounterClockwise = true);

/// <summary>
/// Request to create a planar opening from existing ETABS point object names.
/// </summary>
public sealed record CreateOpeningByPointsRequest(
    IReadOnlyList<string> PointNames,
    string UserName = "");

/// <summary>
/// Detailed slab or deck section property inspection record (GAP-12).
/// </summary>
public sealed record SlabSectionDetails(
    string Name,
    AreaSectionKind AreaSectionKind,
    string SlabType,
    string ShellType,
    string MaterialName,
    CanonicalValue Thickness,
    int Color,
    string? Notes,
    AreaStiffnessModifiers StiffnessModifiers);

/// <summary>
/// Detailed wall section property inspection record (GAP-13).
/// </summary>
public sealed record WallSectionDetails(
    string Name,
    AreaSectionKind AreaSectionKind,
    string WallType,
    string ShellType,
    string MaterialName,
    CanonicalValue Thickness,
    int Color,
    string? Notes,
    AreaStiffnessModifiers StiffnessModifiers);
