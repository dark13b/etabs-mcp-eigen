using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Domain.Editing;

/// <summary>
/// Well-known capability status tokens reported when ETABS OAPI lacks a native method.
/// </summary>
public static class DesignCapabilityStatus
{
    public const string NativeOapiUnsupported = "NATIVE_OAPI_UNSUPPORTED";
}

/// <summary>
/// Concrete frame section rebar classification returned by <c>cPropFrame.GetTypeRebar</c>.
/// </summary>
public enum ConcreteRebarDesignType
{
    None = 0,
    Column = 1,
    Beam = 2
}

/// <summary>
/// Longitudinal bar arrangement pattern for <c>cPropFrame.SetRebarColumn</c>.
/// </summary>
public enum ColumnRebarPattern
{
    Rectangular = 1,
    Circular = 2
}

/// <summary>
/// Transverse confinement type for <c>cPropFrame.SetRebarColumn</c>.
/// </summary>
public enum ColumnConfinementType
{
    Ties = 1,
    Spiral = 2
}

/// <summary>
/// Frame design procedure codes used by <c>cFrameObj.GetDesignProcedure</c> and <c>SetDesignProcedure</c>.
/// </summary>
public enum FrameDesignProcedure
{
    SteelFrame = 1,
    ConcreteFrame = 2,
    CompositeBeam = 3,
    SteelJoist = 4,
    NoDesign = 7,
    CompositeColumn = 13
}

/// <summary>
/// Structural design domain targeted by design code and combination operations.
/// </summary>
public enum ConcreteDesignDomain
{
    Concrete,
    Steel,
    ShearWall,
    ConcreteSlab
}

/// <summary>
/// Canonical SI input for <c>cPropFrame.SetRebarBeam</c>.
/// Covers are in meters (<c>m</c>) and reinforcement areas are in square meters (<c>m²</c>).
/// </summary>
public sealed record ConcreteBeamRebarDefinition(
    string SectionName,
    string LongitudinalRebarMaterial,
    string ConfinementRebarMaterial,
    double CoverTopMeters,
    double CoverBottomMeters,
    double TopLeftAreaSquareMeters = 0,
    double TopRightAreaSquareMeters = 0,
    double BottomLeftAreaSquareMeters = 0,
    double BottomRightAreaSquareMeters = 0);

/// <summary>
/// Verified readback of a concrete beam rebar definition in canonical SI units.
/// </summary>
public sealed record ConcreteBeamRebarReadback(
    string SectionName,
    string LongitudinalRebarMaterial,
    string ConfinementRebarMaterial,
    CanonicalValue CoverTop,
    CanonicalValue CoverBottom,
    CanonicalValue TopLeftArea,
    CanonicalValue TopRightArea,
    CanonicalValue BottomLeftArea,
    CanonicalValue BottomRightArea,
    ConcreteRebarDesignType VerifiedRebarType);

/// <summary>
/// Canonical SI input for <c>cPropFrame.SetRebarColumn</c>.
/// Cover and tie spacing are in meters (<c>m</c>).
/// When <see cref="RebarSize"/> or <see cref="TieSize"/> is omitted, ETABS-registered sizes are resolved
/// from <c>PropRebar.GetNameList()</c>; explicit unknown sizes fail validation.
/// </summary>
public sealed record ConcreteColumnRebarDefinition(
    string SectionName,
    string LongitudinalRebarMaterial,
    string ConfinementRebarMaterial,
    ColumnRebarPattern Pattern,
    ColumnConfinementType ConfinementType,
    double CoverMeters,
    int NumberCircularBars,
    int NumberBarsAlong3Axis,
    int NumberBarsAlong2Axis,
    string? RebarSize = null,
    string? TieSize = null,
    double TieSpacingMeters = 0.15,
    int Number2DirTieBars = 2,
    int Number3DirTieBars = 2,
    bool ToBeDesigned = true);

/// <summary>
/// Verified readback of a concrete column rebar definition in canonical SI units.
/// </summary>
public sealed record ConcreteColumnRebarReadback(
    string SectionName,
    string LongitudinalRebarMaterial,
    string ConfinementRebarMaterial,
    ColumnRebarPattern Pattern,
    ColumnConfinementType ConfinementType,
    CanonicalValue Cover,
    int NumberCircularBars,
    int NumberBarsAlong3Axis,
    int NumberBarsAlong2Axis,
    string RebarSize,
    string TieSize,
    CanonicalValue TieSpacing,
    int Number2DirTieBars,
    int Number3DirTieBars,
    bool ToBeDesigned,
    ConcreteRebarDesignType VerifiedRebarType);

/// <summary>
/// Rebar bar definition registered in ETABS <c>PropRebar</c> in canonical SI units.
/// </summary>
public sealed record RebarBarDefinition(
    string Name,
    CanonicalValue Area,
    CanonicalValue Diameter);

/// <summary>
/// Native readback of a frame object's design orientation, design procedure, and section rebar classification.
/// </summary>
public sealed record FrameDesignClassificationInfo(
    string FrameName,
    string SectionName,
    string DesignOrientation,
    int DesignProcedureCode,
    string DesignProcedureName,
    ConcreteRebarDesignType SectionRebarType);

/// <summary>
/// Active design code or truthful unsupported status for a design domain.
/// </summary>
public sealed record ConcreteDesignCodeInfo(
    string DesignDomain,
    string CodeName,
    bool IsSupported = true,
    string? StatusCode = null,
    string? Notes = null);

/// <summary>
/// Strength load combination selection for a design domain.
/// </summary>
public sealed record DesignStrengthComboSelection(
    string DesignDomain,
    IReadOnlyList<string> StrengthCombos,
    string Source,
    bool IsSupported = true,
    string? StatusCode = null,
    string? Notes = null);

/// <summary>
/// Concrete frame design overwrite value read from or written to the active design code.
/// </summary>
public sealed record ConcreteDesignOverwriteInfo(
    string FrameName,
    string CodeName,
    int Item,
    double Value,
    bool ProgramDetermined);

/// <summary>
/// Concrete frame design preference value read from or written to the active design code.
/// </summary>
public sealed record ConcreteDesignPreferenceInfo(
    string CodeName,
    int Item,
    double Value);

/// <summary>
/// Rich concrete frame design preference item with semantic key, label, enum display value, and availability status.
/// </summary>
public sealed record ConcreteDesignPreferenceItemInfo(
    string CodeName,
    int Item,
    string Key,
    string Label,
    double? Value,
    string? DisplayValue,
    string Status = ConcreteDesignCodeSchema.PreferenceStatusActive,
    string? Notes = null);

/// <summary>
/// Full concrete frame design preferences snapshot for the active concrete design code.
/// </summary>
public sealed record ConcreteDesignPreferencesReport(
    string CodeName,
    string NormalizedCodeKey,
    IReadOnlyList<ConcreteDesignPreferenceItemInfo> Items,
    IReadOnlyList<string>? SelectedStrengthCombos = null);

/// <summary>
/// Rich concrete frame design per-frame overwrite item explicitly distinguishing
/// native program default vs user overwrite vs uninitialized pre-design default.
/// </summary>
public sealed record ConcreteDesignOverwriteItemInfo(
    string FrameName,
    string CodeName,
    int Item,
    string Key,
    string Label,
    string Source,
    bool ProgramDetermined,
    double? UserOverwriteValue,
    double? EffectiveValue,
    string? DisplayValue,
    string? Notes = null);

/// <summary>
/// Per-frame concrete design overwrite inspection report.
/// </summary>
public sealed record ConcreteDesignFrameOverwritesReport(
    string FrameName,
    string CodeName,
    string NormalizedCodeKey,
    IReadOnlyList<ConcreteDesignOverwriteItemInfo> Items);

/// <summary>
/// Bulk overwrite assignment or reset result across frames or an ETABS group.
/// </summary>
public sealed record ConcreteDesignBulkOverwriteResult(
    string CodeName,
    int Item,
    string Key,
    string TargetType,
    int AppliedCount,
    bool WasReset,
    IReadOnlyList<ConcreteDesignOverwriteItemInfo>? FrameReadbacks = null);

/// <summary>
/// 8-element frame section stiffness modifiers in ETABS OAPI order:
/// [Area, As2, As3, Torsion, I22, I33, Mass, Weight].
/// </summary>
public sealed record FrameSectionStiffnessModifiers(
    double Area,
    double ShearArea2,
    double ShearArea3,
    double TorsionJ,
    double Inertia22,
    double Inertia33,
    double Mass,
    double Weight);

/// <summary>
/// Concrete rebar summary attached to a detailed frame section inspection record.
/// </summary>
public sealed record FrameSectionRebarSummary(
    ConcreteRebarDesignType RebarType,
    ConcreteBeamRebarReadback? BeamRebar,
    ConcreteColumnRebarReadback? ColumnRebar);

/// <summary>
/// Full frame section geometry, section properties, rebar classification, and stiffness modifiers in canonical SI units.
/// </summary>
public sealed record DetailedFrameSectionInfo(
    string Name,
    string SectionType,
    string MaterialName,
    CanonicalValue DepthT3,
    CanonicalValue WidthT2,
    CanonicalValue? FlangeThicknessTf,
    CanonicalValue? WebThicknessTw,
    CanonicalValue Area,
    CanonicalValue As2,
    CanonicalValue As3,
    CanonicalValue TorsionJ,
    CanonicalValue I22,
    CanonicalValue I33,
    ConcreteRebarDesignType ConcreteDesignType,
    FrameSectionRebarSummary? RebarSummary,
    FrameSectionStiffnessModifiers StiffnessModifiers);

/// <summary>
/// Structured capability status returned for operations unavailable in native ETABS 22.7 OAPI.
/// </summary>
public sealed record DesignCapabilityStatusResult(
    string Capability,
    bool IsSupported,
    string StatusCode,
    string Message,
    string? SuggestedWorkaround = null);

/// <summary>
/// Shear-wall pier design summary row in canonical SI units.
/// </summary>
public sealed record ShearWallPierDesignSummary(
    string Story,
    string PierLabel,
    string Station,
    string DesignType,
    string PierSectionType,
    string EdgeBar,
    string EndBar,
    CanonicalValue BarSpacing,
    double ReinforcementPercent,
    double CurrentPercent,
    double DemandCapacityRatio,
    string PierLeg,
    CanonicalValue AreaSteelLeft,
    CanonicalValue AreaSteelRight,
    CanonicalValue ShearAreaPerLength,
    CanonicalValue CompressiveStressLeft,
    CanonicalValue CompressiveStressRight,
    CanonicalValue StressLimitLeft,
    CanonicalValue StressLimitRight,
    string? WarningMessage,
    string? ErrorMessage);

/// <summary>
/// Shear-wall spandrel design summary row in canonical SI units.
/// </summary>
public sealed record ShearWallSpandrelDesignSummary(
    string Story,
    string SpandrelLabel,
    string Station,
    CanonicalValue TopRebarArea,
    double TopRebarRatio,
    string TopRebarCombo,
    CanonicalValue TopMoment,
    CanonicalValue BottomRebarArea,
    double BottomRebarRatio,
    string BottomRebarCombo,
    CanonicalValue BottomMoment,
    CanonicalValue VerticalShearArea,
    CanonicalValue HorizontalShearArea,
    string ShearCombo,
    CanonicalValue ShearForce,
    CanonicalValue DiagonalRebarArea,
    string ShearDiagonalCombo,
    CanonicalValue DiagonalShearForce,
    string? WarningMessage,
    string? ErrorMessage);

/// <summary>
/// Concrete slab/mat punching shear design row parsed from <c>Concrete Slab Design - Punching Shear Data</c>.
/// </summary>
public sealed record SlabPunchingShearResult(
    string Story,
    string PointName,
    CanonicalValue GlobalX,
    CanonicalValue GlobalY,
    string? ReinforcementType,
    string Status,
    double? DemandCapacityRatio,
    int? NumberOfRails,
    int? StudsPerRail,
    string? ControllingCombo,
    CanonicalValue? MaxShearStress,
    CanonicalValue? ShearStressCapacity,
    CanonicalValue? EffectiveDepth,
    CanonicalValue? CriticalPerimeter,
    string? ColumnLocation);

/// <summary>
/// Structured punching shear report that explicitly signals whether design results exist.
/// </summary>
public sealed record SlabPunchingShearReport(
    string TableKey,
    bool HasResults,
    IReadOnlyList<SlabPunchingShearResult> Results,
    string? StatusMessage = null);
