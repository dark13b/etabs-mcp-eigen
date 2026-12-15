using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Domain.Editing;

/// <summary>
/// Dimensionless frame stiffness, mass, and weight modifiers in exact ETABS OAPI 8-element order:
/// <c>[Area, As2, As3, Torsion, I22, I33, Mass, Weight]</c>.
/// </summary>
public sealed record FrameStiffnessModifiers(
    double Area,
    double As2,
    double As3,
    double Torsion,
    double I22,
    double I33,
    double Mass,
    double Weight)
{
    public const int OapiArrayLength = 8;

    public static FrameStiffnessModifiers Unmodified { get; } = new(1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);

    /// <summary>
    /// Validates modifiers for write operations. Axial area and bending inertias (<see cref="Area"/>,
    /// <see cref="I22"/>, <see cref="I33"/>) must be finite and strictly positive (&gt; 0);
    /// shear areas, torsion, mass, and weight (<see cref="As2"/>, <see cref="As3"/>, <see cref="Torsion"/>,
    /// <see cref="Mass"/>, <see cref="Weight"/>) must be finite and non-negative (&gt;= 0).
    /// </summary>
    public void ValidateForWrite()
    {
        RequireStrictlyPositive(Area, nameof(Area));
        RequireNonNegative(As2, nameof(As2));
        RequireNonNegative(As3, nameof(As3));
        RequireNonNegative(Torsion, nameof(Torsion));
        RequireStrictlyPositive(I22, nameof(I22));
        RequireStrictlyPositive(I33, nameof(I33));
        RequireNonNegative(Mass, nameof(Mass));
        RequireNonNegative(Weight, nameof(Weight));
    }

    public double[] ToOapiArray()
    {
        ValidateForWrite();
        return [Area, As2, As3, Torsion, I22, I33, Mass, Weight];
    }

    public static FrameStiffnessModifiers FromOapiArray(double[]? values)
    {
        if (values is null || values.Length != OapiArrayLength)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Expected {OapiArrayLength} frame stiffness modifiers from ETABS OAPI, received {values?.Length ?? 0}.");
        }

        for (var i = 0; i < OapiArrayLength; i++)
        {
            if (!double.IsFinite(values[i]) || values[i] < 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"ETABS returned invalid frame stiffness modifier at index {i}: {values[i]}.");
            }
        }

        return new FrameStiffnessModifiers(
            values[0], values[1], values[2], values[3],
            values[4], values[5], values[6], values[7]);
    }

    /// <summary>
    /// Computes the effective frame modifiers when both section-property and object-assignment
    /// modifiers are present (component-wise product: section * object).
    /// </summary>
    public FrameStiffnessModifiers CombineWith(FrameStiffnessModifiers objectModifiers)
    {
        ArgumentNullException.ThrowIfNull(objectModifiers);
        return new FrameStiffnessModifiers(
            Area * objectModifiers.Area,
            As2 * objectModifiers.As2,
            As3 * objectModifiers.As3,
            Torsion * objectModifiers.Torsion,
            I22 * objectModifiers.I22,
            I33 * objectModifiers.I33,
            Mass * objectModifiers.Mass,
            Weight * objectModifiers.Weight);
    }

    public bool Matches(FrameStiffnessModifiers other, double tolerance = 1e-6)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Math.Abs(Area - other.Area) <= tolerance
            && Math.Abs(As2 - other.As2) <= tolerance
            && Math.Abs(As3 - other.As3) <= tolerance
            && Math.Abs(Torsion - other.Torsion) <= tolerance
            && Math.Abs(I22 - other.I22) <= tolerance
            && Math.Abs(I33 - other.I33) <= tolerance
            && Math.Abs(Mass - other.Mass) <= tolerance
            && Math.Abs(Weight - other.Weight) <= tolerance;
    }

    private static void RequireStrictlyPositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Frame stiffness modifier '{name}' must be finite and strictly positive (> 0), got {value}.");
        }
    }

    private static void RequireNonNegative(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Frame stiffness modifier '{name}' must be finite and non-negative (>= 0), got {value}.");
        }
    }
}

/// <summary>
/// Dimensionless area/shell stiffness, mass, and weight modifiers in exact ETABS OAPI 10-element order:
/// <c>[F11, F22, F12, M11, M22, M12, V13, V23, Mass, Weight]</c>.
/// </summary>
public sealed record AreaStiffnessModifiers(
    double F11,
    double F22,
    double F12,
    double M11,
    double M22,
    double M12,
    double V13,
    double V23,
    double Mass,
    double Weight)
{
    public const int OapiArrayLength = 10;

    public static AreaStiffnessModifiers Unmodified { get; } = new(1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);

    public void ValidateForWrite()
    {
        RequireNonNegative(F11, nameof(F11));
        RequireNonNegative(F22, nameof(F22));
        RequireNonNegative(F12, nameof(F12));
        RequireNonNegative(M11, nameof(M11));
        RequireNonNegative(M22, nameof(M22));
        RequireNonNegative(M12, nameof(M12));
        RequireNonNegative(V13, nameof(V13));
        RequireNonNegative(V23, nameof(V23));
        RequireNonNegative(Mass, nameof(Mass));
        RequireNonNegative(Weight, nameof(Weight));
    }

    public double[] ToOapiArray()
    {
        ValidateForWrite();
        return [F11, F22, F12, M11, M22, M12, V13, V23, Mass, Weight];
    }

    public static AreaStiffnessModifiers FromOapiArray(double[]? values)
    {
        if (values is null || values.Length != OapiArrayLength)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Expected {OapiArrayLength} area stiffness modifiers from ETABS OAPI, received {values?.Length ?? 0}.");
        }

        for (var i = 0; i < OapiArrayLength; i++)
        {
            if (!double.IsFinite(values[i]) || values[i] < 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"ETABS returned invalid area stiffness modifier at index {i}: {values[i]}.");
            }
        }

        return new AreaStiffnessModifiers(
            values[0], values[1], values[2], values[3], values[4],
            values[5], values[6], values[7], values[8], values[9]);
    }

    /// <summary>
    /// Computes the effective area modifiers when both section-property and object-assignment
    /// modifiers are present (component-wise product: section * object).
    /// </summary>
    public AreaStiffnessModifiers CombineWith(AreaStiffnessModifiers objectModifiers)
    {
        ArgumentNullException.ThrowIfNull(objectModifiers);
        return new AreaStiffnessModifiers(
            F11 * objectModifiers.F11,
            F22 * objectModifiers.F22,
            F12 * objectModifiers.F12,
            M11 * objectModifiers.M11,
            M22 * objectModifiers.M22,
            M12 * objectModifiers.M12,
            V13 * objectModifiers.V13,
            V23 * objectModifiers.V23,
            Mass * objectModifiers.Mass,
            Weight * objectModifiers.Weight);
    }

    public bool Matches(AreaStiffnessModifiers other, double tolerance = 1e-6)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Math.Abs(F11 - other.F11) <= tolerance
            && Math.Abs(F22 - other.F22) <= tolerance
            && Math.Abs(F12 - other.F12) <= tolerance
            && Math.Abs(M11 - other.M11) <= tolerance
            && Math.Abs(M22 - other.M22) <= tolerance
            && Math.Abs(M12 - other.M12) <= tolerance
            && Math.Abs(V13 - other.V13) <= tolerance
            && Math.Abs(V23 - other.V23) <= tolerance
            && Math.Abs(Mass - other.Mass) <= tolerance
            && Math.Abs(Weight - other.Weight) <= tolerance;
    }

    private static void RequireNonNegative(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Area stiffness modifier '{name}' must be finite and non-negative (>= 0), got {value}.");
        }
    }
}

public sealed record FrameStiffnessModifierWriteResult(
    string TargetName,
    string TargetKind,
    FrameStiffnessModifiers Requested,
    FrameStiffnessModifiers Readback,
    bool Verified,
    IReadOnlyList<string> Warnings);

public sealed record AreaStiffnessModifierWriteResult(
    string TargetName,
    string TargetKind,
    AreaStiffnessModifiers Requested,
    AreaStiffnessModifiers Readback,
    bool Verified,
    IReadOnlyList<string> Warnings);

public sealed record FrameStiffnessModifierDeleteResult(
    string FrameName,
    FrameStiffnessModifiers ReadbackAfterDelete,
    bool ResetToUnity);

public sealed record AreaStiffnessModifierDeleteResult(
    string AreaName,
    AreaStiffnessModifiers ReadbackAfterDelete,
    bool ResetToUnity);

public sealed record EffectiveFrameStiffnessModifiers(
    string FrameName,
    string SectionName,
    FrameStiffnessModifiers SectionModifiers,
    FrameStiffnessModifiers ObjectModifiers,
    FrameStiffnessModifiers EffectiveModifiers);

public sealed record EffectiveAreaStiffnessModifiers(
    string AreaName,
    string SectionName,
    AreaStiffnessModifiers SectionModifiers,
    AreaStiffnessModifiers ObjectModifiers,
    AreaStiffnessModifiers EffectiveModifiers);

/// <summary>
/// Frame local-axis metadata and I/J connectivity readback.
/// Note: <c>cFrameObj.GetLocalAxesAdvanced</c> and <c>cFrameObj.SetLocalAxesAdvanced</c> are
/// unsupported in ETABS 22.7 OAPI (only <c>cLinkObj</c> exposes advanced local axes).
/// </summary>
public sealed record FrameLocalAxesInfo(
    string FrameName,
    double AngleDegrees,
    bool IsAdvanced,
    string PointI,
    string PointJ,
    IReadOnlyList<double>? TransformationMatrix,
    bool AdvancedAxesSupportedInOapi,
    string AdvancedAxesLimitationNote,
    string ConnectivityCanonicalizationNote)
{
    public const string AdvancedAxesUnsupportedMessage =
        "FrameObj.GetLocalAxesAdvanced and FrameObj.SetLocalAxesAdvanced are unsupported in ETABS 22.7 OAPI (only LinkObj supports advanced local axes).";

    public const string CanonicalizationBehaviorMessage =
        "ETABS FrameObj.AddByPoint automatically canonicalizes I/J connectivity (e.g., top-to-bottom columns flip to bottom-to-top local-1 = +Z; -X beams flip to +X). Always verify orientation against readback PointI and PointJ.";
}

public sealed record FrameLocalAxesWriteResult(
    string FrameName,
    double RequestedAngleDegrees,
    double ReadbackAngleDegrees,
    bool ReadbackIsAdvanced,
    string PointI,
    string PointJ,
    string? ExpectedPointI,
    string? ExpectedPointJ,
    bool? ConnectivityWasCanonicalized,
    bool Verified,
    bool AdvancedAxesSupportedInOapi,
    string AdvancedAxesLimitationNote,
    IReadOnlyList<string> Notices);

/// <summary>
/// Concrete stress-strain curve parameters from <c>PropMaterial.GetOConcrete_1</c> / <c>SetOConcrete_1</c>.
/// </summary>
public sealed record ConcreteStressStrainParameters(
    int SsType,
    int SsHysType,
    double StrainAtFc,
    double StrainUltimate,
    double FinalSlope,
    double FrictionAngle = 0,
    double DilatationalAngle = 0);

/// <summary>
/// Structural steel stress-strain curve parameters from <c>PropMaterial.GetOSteel_1</c> / <c>SetOSteel_1</c>.
/// </summary>
public sealed record SteelStressStrainParameters(
    int SsType,
    int SsHysType,
    double StrainAtHardening,
    double StrainAtMaxStress,
    double StrainAtRupture,
    double FinalSlope);

/// <summary>
/// Reinforcing bar stress-strain curve parameters from <c>PropMaterial.GetORebar_1</c> / <c>SetORebar_1</c>.
/// </summary>
public sealed record RebarStressStrainParameters(
    int SsType,
    int SsHysType,
    double StrainAtHardening,
    double StrainUltimate,
    double FinalSlope,
    bool UseCaltransSsDefaults);

/// <summary>
/// Engineering material properties in canonical SI units:
/// stresses/moduli in <c>kN/m²</c>, thermal expansion in <c>1/°C</c>,
/// unit weight in <c>kN/m³</c>, and mass density in <c>kN·s²/m⁴</c> (<c>Mg/m³</c>).
/// </summary>
public sealed record MaterialEngineeringProperties(
    string Name,
    string MaterialType,
    int Subtype,
    double ElasticModulus,
    double PoissonRatio,
    double ThermalCoeff,
    double ShearModulus,
    double UnitWeight,
    double MassDensity,
    double? ConcreteFc = null,
    bool? IsLightweight = null,
    double? FcsFactor = null,
    ConcreteStressStrainParameters? ConcreteStressStrainParams = null,
    double? SteelFy = null,
    double? SteelFu = null,
    double? SteelEFy = null,
    double? SteelEFu = null,
    double? RebarFy = null,
    double? RebarFu = null,
    double? RebarEFy = null,
    double? RebarEFu = null,
    SteelStressStrainParameters? SteelStressStrainParams = null,
    RebarStressStrainParameters? RebarStressStrainParams = null);

/// <summary>
/// Request payload to create or update an ETABS material with explicit engineering properties
/// in canonical SI units (<c>kN, m, C</c>). Never silently substitutes ETABS defaults for
/// supplied <c>fc'</c>, <c>fy</c>, <c>fu</c>, or unit weight/mass density.
/// </summary>
public sealed record MaterialEngineeringWriteRequest(
    string Name,
    string MaterialType,
    double ElasticModulusKnPerM2,
    double PoissonRatio,
    double ThermalCoeffPerC,
    double? UnitWeightKnPerM3 = null,
    double? MassDensityKnS2PerM4 = null,
    double? ConcreteFcKnPerM2 = null,
    bool? IsLightweight = null,
    double? FcsFactor = null,
    ConcreteStressStrainParameters? ConcreteStressStrainParams = null,
    double? SteelFyKnPerM2 = null,
    double? SteelFuKnPerM2 = null,
    double? SteelEFyKnPerM2 = null,
    double? SteelEFuKnPerM2 = null,
    SteelStressStrainParameters? SteelStressStrainParams = null,
    double? RebarFyKnPerM2 = null,
    double? RebarFuKnPerM2 = null,
    double? RebarEFyKnPerM2 = null,
    double? RebarEFuKnPerM2 = null,
    RebarStressStrainParameters? RebarStressStrainParams = null);

public sealed record MaterialEngineeringWriteResult(
    string MaterialName,
    MaterialEngineeringProperties Requested,
    MaterialEngineeringProperties Readback,
    bool Verified,
    IReadOnlyList<string> Notices);
