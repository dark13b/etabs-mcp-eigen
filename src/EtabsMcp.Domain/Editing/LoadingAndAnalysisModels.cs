namespace EtabsMcp.Domain.Editing;

/// <summary>
/// Six-component auto-seismic direction and accidental eccentricity flags matching ETABS <c>nDir</c> (<c>bool[6]</c>).
/// </summary>
public sealed record AutoSeismicDirections(
    bool X,
    bool XPlusEcc,
    bool XMinusEcc,
    bool Y,
    bool YPlusEcc,
    bool YMinusEcc);

/// <summary>
/// Auto-seismic load pattern definition for ASCE 7-16 via native OAPI (<c>cAutoSeismic.GetASCE716</c> / <c>SetASCE716_1</c>).
/// Elevations are in canonical SI meters.
/// </summary>
public sealed record AutoSeismicAsce716Definition(
    string PatternName,
    AutoSeismicDirections Directions,
    double EccentricityRatio,
    int PeriodFlag,
    int CtType,
    double UserPeriodSeconds,
    bool UserZRange,
    double TopZMeters,
    double BottomZMeters,
    double R,
    double Omega0,
    double Cd,
    double ImportanceFactor,
    double Ss,
    double S1,
    double TlSeconds,
    int SiteClass,
    double Fa,
    double Fv,
    string? CodeName = null);

/// <summary>
/// Auto-seismic load pattern definition for ASCE 7-22 backed by ETABS DatabaseTables
/// (<c>"Load Pattern Definitions - Auto Seismic - ASCE 7-22"</c>).
/// </summary>
public sealed record AutoSeismicAsce722Definition(
    string PatternName,
    AutoSeismicDirections Directions,
    double EccentricityRatio,
    string? TopStory = null,
    string? BottomStory = null,
    string PeriodType = "Program Calculated",
    string? CtAndX = null,
    double? UserPeriodSeconds = null,
    double? Sds = null,
    double? Sd1 = null,
    double? TlSeconds = null,
    string? SiteClass = null,
    double? S1 = null,
    double R = 1.0,
    double ImportanceFactor = 1.0,
    double Omega0 = 1.0,
    double Cd = 1.0,
    string? MethodType = null,
    string? ResponseSpectrumFunction = null,
    string? CodeName = null);

/// <summary>
/// Single (Period, Spectral Acceleration) point on a response spectrum curve.
/// </summary>
public sealed record ResponseSpectrumPoint(
    double PeriodSeconds,
    double Value);

/// <summary>
/// Evaluated response spectrum function curve returned by <c>cFunction.GetValues</c>.
/// </summary>
public sealed record ResponseSpectrumFunctionCurve(
    string Name,
    int FunctionType,
    int AdditionalType,
    IReadOnlyList<ResponseSpectrumPoint> Points);

/// <summary>
/// User-defined response spectrum function backed by <c>"Functions - Response Spectrum - User Defined"</c>.
/// </summary>
public sealed record UserResponseSpectrumFunctionDefinition(
    string Name,
    double DampingRatio,
    IReadOnlyList<ResponseSpectrumPoint> Points);

/// <summary>
/// ASCE 7-16 response spectrum function backed by <c>"Functions - Response Spectrum - ASCE7-16"</c>.
/// </summary>
public sealed record Asce716ResponseSpectrumFunctionDefinition(
    string Name,
    double Ss,
    double S1,
    double TlSeconds,
    string SiteClass,
    double? Fa = null,
    double? Fv = null,
    double DampingRatio = 0.05);

/// <summary>
/// ASCE 7-22 response spectrum function backed by <c>"Functions - Response Spectrum - ASCE7-22"</c>.
/// </summary>
public sealed record Asce722ResponseSpectrumFunctionDefinition(
    string Name,
    double? Sds,
    double? Sd1,
    double? Sms,
    double? Sm1,
    double TlSeconds,
    string SiteClass,
    double DampingRatio = 0.05,
    string? Direction = null,
    string? SpectrumType = null);

/// <summary>
/// Single directional load assignment within a response spectrum load case.
/// Translational scale factors (<c>U1</c>, <c>U2</c>, <c>U3</c>) are in canonical SI <c>m/s^2</c>;
/// rotational scale factors (<c>R1</c>, <c>R2</c>, <c>R3</c>) are in <c>rad/s^2</c>.
/// </summary>
public sealed record ResponseSpectrumLoadEntry(
    string LoadName,
    string FunctionName,
    double ScaleFactor,
    string CoordinateSystem = "Global",
    double AngleDegrees = 0.0);

/// <summary>
/// Full response spectrum load case configuration combining native OAPI and
/// <c>"Load Case Definitions - Response Spectrum"</c> table properties.
/// </summary>
public sealed record ResponseSpectrumLoadCaseDefinition(
    string Name,
    string ModalCase,
    IReadOnlyList<ResponseSpectrumLoadEntry> Loads,
    double EccentricityRatio = 0.05,
    double DampingRatio = 0.05,
    string ModalCombination = "CQC",
    string DirectionalCombination = "SRSS",
    double? AbsScaleFactor = null,
    string? RigidResponseType = null,
    double? F1 = null,
    double? F2 = null,
    double? Td = null,
    string? DesignType = null);

/// <summary>
/// Single load entry in a linear static load case (<c>LoadType</c> is <c>"Load"</c> or <c>"Accel"</c>).
/// </summary>
public sealed record StaticLinearLoadEntry(
    string LoadType,
    string LoadName,
    double ScaleFactor);

/// <summary>
/// Multi-pattern linear static load case definition.
/// </summary>
public sealed record StaticLinearLoadCaseDefinition(
    string Name,
    IReadOnlyList<StaticLinearLoadEntry> Loads,
    string? InitialCase = null);

/// <summary>
/// Single load entry in a Modal Eigen load case.
/// </summary>
public sealed record ModalEigenLoadEntry(
    string LoadType,
    string LoadName,
    double TargetParticipationRatio,
    bool StaticCorrection);

/// <summary>
/// Modal Eigen load case configuration.
/// </summary>
public sealed record ModalEigenCaseDefinition(
    string Name,
    int MaxModes,
    int MinModes,
    double? ShiftFrequency = null,
    double? CutoffFrequency = null,
    double? ConvergenceTolerance = null,
    bool? AllowAutoFrequencyShift = null,
    IReadOnlyList<ModalEigenLoadEntry>? Loads = null);

/// <summary>
/// Single load entry in a Modal Ritz load case.
/// </summary>
public sealed record ModalRitzLoadEntry(
    string LoadType,
    string LoadName,
    int MaxCycles,
    double TargetParticipationRatio);

/// <summary>
/// Modal Ritz load case configuration.
/// </summary>
public sealed record ModalRitzCaseDefinition(
    string Name,
    int MaxModes,
    int MinModes,
    IReadOnlyList<ModalRitzLoadEntry>? Loads = null);

/// <summary>
/// Comprehensive load case inspection payload covering static linear, modal eigen/ritz,
/// response spectrum, and static nonlinear geometric nonlinearity details.
/// </summary>
public sealed record LoadCaseDetails(
    string Name,
    string CaseType,
    int SubType,
    string DesignType,
    int DesignTypeOption,
    int AutoCreated,
    StaticLinearLoadCaseDefinition? StaticLinear = null,
    ModalEigenCaseDefinition? ModalEigen = null,
    ModalRitzCaseDefinition? ModalRitz = null,
    ResponseSpectrumLoadCaseDefinition? ResponseSpectrum = null,
    StaticNonlinearGeometricNonlinearity? StaticNonlinear = null);

/// <summary>
/// Single term in a load combination (<c>CaseType</c> is <c>"LoadCase"</c> or <c>"LoadCombo"</c>).
/// </summary>
public sealed record LoadCombinationTerm(
    string CaseType,
    string CaseName,
    double ScaleFactor);

/// <summary>
/// Detailed load combination definition with combination type and every constituent term.
/// </summary>
public sealed record LoadCombinationDetails(
    string Name,
    string CombinationType,
    int CombinationTypeCode,
    IReadOnlyList<LoadCombinationTerm> Terms);

/// <summary>
/// Readback representation of a distributed line load on a frame object in canonical SI units
/// (<c>kN/m</c> for force per length, <c>kN-m/m</c> for moment per length, distances in <c>m</c>).
/// </summary>
public sealed record FrameDistributedLoadItem(
    string FrameName,
    string LoadPattern,
    int LoadType,
    string LoadTypeName,
    string CoordinateSystem,
    int Direction,
    double RelativeStart,
    double RelativeEnd,
    double AbsoluteStartMeters,
    double AbsoluteEndMeters,
    double StartValue,
    double EndValue,
    string ValueUnit);

/// <summary>
/// Write request for a frame distributed line load in canonical SI units
/// (<c>kN/m</c> when <c>LoadType == 1</c>, <c>kN-m/m</c> when <c>LoadType == 2</c>;
/// distances are relative <c>[0, 1]</c> when <c>RelativeDistance == true</c>, otherwise meters).
/// </summary>
public sealed record FrameDistributedLoadAssignment(
    string FrameName,
    string LoadPattern,
    int LoadType,
    int Direction,
    double StartDistance,
    double EndDistance,
    double StartValue,
    double EndValue,
    string CoordinateSystem = "Global",
    bool RelativeDistance = true,
    bool Replace = true);

/// <summary>
/// Single load pattern and scale factor entry for iterative load-based global P-Delta analysis.
/// </summary>
public sealed record PDeltaLoadEntry(
    string LoadPattern,
    double ScaleFactor);

/// <summary>
/// Global P-Delta analysis option backed by <c>"P-Delta Option Definition"</c>.
/// </summary>
public sealed record GlobalPDeltaOptions(
    string Method,
    IReadOnlyList<PDeltaLoadEntry> Loads,
    double? RelativeConvergenceTolerance = null,
    int? MaxIterations = null);

/// <summary>
/// Per-case geometric nonlinearity setting for a Static Nonlinear load case
/// (<c>0</c> = None, <c>1</c> = P-Delta, <c>2</c> = P-Delta plus Large Displacements).
/// </summary>
public sealed record StaticNonlinearGeometricNonlinearity(
    string CaseName,
    int NonlinearGeometryTypeCode,
    string NonlinearGeometryTypeName);
