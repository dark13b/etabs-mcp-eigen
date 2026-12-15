using ETABSv1;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Gateway;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.UnitTests;

public sealed class Phase4StiffnessAndMaterialsTests
{
    // -------------------------------------------------------------------------
    // P0-01: Frame & Area Stiffness Modifiers
    // -------------------------------------------------------------------------

    [Fact]
    public void FrameStiffnessModifiers_ToAndFromOapiArray_PreservesExact8ElementOrder()
    {
        var input = new FrameStiffnessModifiers(
            Area: 0.81,
            As2: 0.82,
            As3: 0.83,
            Torsion: 0.84,
            I22: 0.85,
            I33: 0.86,
            Mass: 0.87,
            Weight: 0.88);

        var array = input.ToOapiArray();

        Assert.Equal(8, array.Length);
        Assert.Equal([0.81, 0.82, 0.83, 0.84, 0.85, 0.86, 0.87, 0.88], array);

        var unpacked = FrameStiffnessModifiers.FromOapiArray(array);
        Assert.Equal(input, unpacked);
        Assert.True(input.Matches(unpacked));
    }

    [Fact]
    public void AreaStiffnessModifiers_ToAndFromOapiArray_PreservesExact10ElementOrder()
    {
        var input = new AreaStiffnessModifiers(
            F11: 0.51,
            F22: 0.52,
            F12: 0.53,
            M11: 0.54,
            M22: 0.55,
            M12: 0.56,
            V13: 0.57,
            V23: 0.58,
            Mass: 0.59,
            Weight: 0.60);

        var array = input.ToOapiArray();

        Assert.Equal(10, array.Length);
        Assert.Equal([0.51, 0.52, 0.53, 0.54, 0.55, 0.56, 0.57, 0.58, 0.59, 0.60], array);

        var unpacked = AreaStiffnessModifiers.FromOapiArray(array);
        Assert.Equal(input, unpacked);
        Assert.True(input.Matches(unpacked));
    }

    [Fact]
    public void FrameStiffnessModifiers_AllowsZeroForShearTorsionMassWeight()
    {
        var modifiers = new FrameStiffnessModifiers(
            Area: 1.0, As2: 0.0, As3: 0.0, Torsion: 0.0,
            I22: 0.35, I33: 0.70, Mass: 0.0, Weight: 0.0);

        var array = modifiers.ToOapiArray();
        Assert.Equal(0.0, array[1]);
        Assert.Equal(0.0, array[2]);
        Assert.Equal(0.0, array[3]);
        Assert.Equal(0.0, array[6]);
        Assert.Equal(0.0, array[7]);
    }

    [Theory]
    [InlineData(0.0, 1.0, 1.0)]
    [InlineData(-0.1, 1.0, 1.0)]
    [InlineData(double.NaN, 1.0, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0, 1.0)]
    [InlineData(1.0, 0.0, 1.0)]
    [InlineData(1.0, -0.5, 1.0)]
    [InlineData(1.0, double.NegativeInfinity, 1.0)]
    [InlineData(1.0, 1.0, 0.0)]
    [InlineData(1.0, 1.0, double.NaN)]
    public void FrameStiffnessModifiers_RejectsNonPositiveOrNonFinitePrimaryStiffness(double area, double i22, double i33)
    {
        var modifiers = new FrameStiffnessModifiers(area, 1.0, 1.0, 1.0, i22, i33, 1.0, 1.0);
        var ex = Assert.Throws<EtabsMcpException>(() => modifiers.ToOapiArray());
        Assert.Equal(ErrorCode.InvalidFilter, ex.Code);
    }

    [Theory]
    [InlineData(-0.01, 1, 1, 1, 1)]
    [InlineData(1, double.NaN, 1, 1, 1)]
    [InlineData(1, 1, double.PositiveInfinity, 1, 1)]
    [InlineData(1, 1, 1, -1.0, 1)]
    [InlineData(1, 1, 1, 1, double.NegativeInfinity)]
    public void FrameStiffnessModifiers_RejectsNegativeOrNonFiniteSecondaryComponents(
        double as2, double as3, double torsion, double mass, double weight)
    {
        var modifiers = new FrameStiffnessModifiers(1.0, as2, as3, torsion, 1.0, 1.0, mass, weight);
        var ex = Assert.Throws<EtabsMcpException>(() => modifiers.ToOapiArray());
        Assert.Equal(ErrorCode.InvalidFilter, ex.Code);
    }

    [Theory]
    [InlineData(-0.1, 1, 1, 1, 1, 1, 1, 1, 1, 1)]
    [InlineData(1, double.NaN, 1, 1, 1, 1, 1, 1, 1, 1)]
    [InlineData(1, 1, 1, double.PositiveInfinity, 1, 1, 1, 1, 1, 1)]
    [InlineData(1, 1, 1, 1, 1, 1, 1, -0.001, 1, 1)]
    [InlineData(1, 1, 1, 1, 1, 1, 1, 1, 1, double.NegativeInfinity)]
    public void AreaStiffnessModifiers_RejectsNegativeOrNonFiniteValues(
        double f11, double f22, double f12, double m11, double m22,
        double m12, double v13, double v23, double mass, double weight)
    {
        var modifiers = new AreaStiffnessModifiers(f11, f22, f12, m11, m22, m12, v13, v23, mass, weight);
        var ex = Assert.Throws<EtabsMcpException>(() => modifiers.ToOapiArray());
        Assert.Equal(ErrorCode.InvalidFilter, ex.Code);
    }

    [Fact]
    public void AreaStiffnessModifiers_AllowsZeroMembraneOrBendingComponents()
    {
        var membraneOnly = new AreaStiffnessModifiers(1.0, 1.0, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
        var arr = membraneOnly.ToOapiArray();
        Assert.Equal([1.0, 1.0, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0], arr);
    }

    [Fact]
    public void FromOapiArray_RejectsWrongLengthsAndNull()
    {
        Assert.Throws<EtabsMcpException>(() => FrameStiffnessModifiers.FromOapiArray(null));
        Assert.Throws<EtabsMcpException>(() => FrameStiffnessModifiers.FromOapiArray([1, 2, 3]));
        Assert.Throws<EtabsMcpException>(() => AreaStiffnessModifiers.FromOapiArray(null));
        Assert.Throws<EtabsMcpException>(() => AreaStiffnessModifiers.FromOapiArray([1, 2, 3, 4, 5, 6, 7, 8]));
    }

    [Fact]
    public void EffectiveFrameModifiers_MultipliesSectionAndObjectComponentWise()
    {
        var section = new FrameStiffnessModifiers(1.0, 0.8, 0.9, 0.25, 0.70, 0.35, 1.0, 1.0);
        var obj = new FrameStiffnessModifiers(0.95, 0.5, 0.5, 0.40, 0.50, 0.80, 1.1, 0.9);

        var result = EtabsGateway.ComputeEffectiveFrameModifiers("B12", "BM400x600", section, obj);

        Assert.Equal("B12", result.FrameName);
        Assert.Equal("BM400x600", result.SectionName);
        Assert.Equal(0.95, result.EffectiveModifiers.Area, 10);
        Assert.Equal(0.40, result.EffectiveModifiers.As2, 10);
        Assert.Equal(0.45, result.EffectiveModifiers.As3, 10);
        Assert.Equal(0.10, result.EffectiveModifiers.Torsion, 10);
        Assert.Equal(0.35, result.EffectiveModifiers.I22, 10);
        Assert.Equal(0.28, result.EffectiveModifiers.I33, 10);
        Assert.Equal(1.10, result.EffectiveModifiers.Mass, 10);
        Assert.Equal(0.90, result.EffectiveModifiers.Weight, 10);
    }

    [Fact]
    public void EffectiveAreaModifiers_MultipliesSectionAndObjectComponentWise()
    {
        var section = new AreaStiffnessModifiers(0.70, 0.70, 0.70, 0.25, 0.25, 0.25, 0.80, 0.80, 1.0, 1.0);
        var obj = new AreaStiffnessModifiers(0.50, 0.60, 0.50, 0.80, 0.40, 0.50, 0.50, 0.25, 1.2, 0.9);

        var result = EtabsGateway.ComputeEffectiveAreaModifiers("F1", "SLAB200", section, obj);

        Assert.Equal(0.35, result.EffectiveModifiers.F11, 10);
        Assert.Equal(0.42, result.EffectiveModifiers.F22, 10);
        Assert.Equal(0.35, result.EffectiveModifiers.F12, 10);
        Assert.Equal(0.20, result.EffectiveModifiers.M11, 10);
        Assert.Equal(0.10, result.EffectiveModifiers.M22, 10);
        Assert.Equal(0.125, result.EffectiveModifiers.M12, 10);
        Assert.Equal(0.40, result.EffectiveModifiers.V13, 10);
        Assert.Equal(0.20, result.EffectiveModifiers.V23, 10);
        Assert.Equal(1.20, result.EffectiveModifiers.Mass, 10);
        Assert.Equal(0.90, result.EffectiveModifiers.Weight, 10);
    }

    [Fact]
    public void BuildModifierWriteResult_FlagsMismatchWhenReadbackDiffers()
    {
        var requested = new FrameStiffnessModifiers(1, 1, 1, 0.1, 0.35, 0.35, 1, 1);
        var mismatchedReadback = new FrameStiffnessModifiers(1, 1, 1, 1.0, 0.35, 0.35, 1, 1);

        var ok = EtabsGateway.BuildFrameModifierWriteResult("BM1", "FrameSection", requested, requested);
        Assert.True(ok.Verified);
        Assert.Empty(ok.Warnings);

        var bad = EtabsGateway.BuildFrameModifierWriteResult("BM1", "FrameSection", requested, mismatchedReadback);
        Assert.False(bad.Verified);
        Assert.Single(bad.Warnings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateIdentifier_RejectsBlankNames(string? invalid)
    {
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateIdentifier(invalid, "frameName"));
        Assert.Equal(ErrorCode.InvalidIdentifier, ex.Code);
    }

    // -------------------------------------------------------------------------
    // P0-05: Frame Local Axes & Connectivity Reconciliation
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ValidateFiniteAngleDegrees_RejectsNonFiniteAngles(double angle)
    {
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateFiniteAngleDegrees(angle));
        Assert.Equal(ErrorCode.InvalidFilter, ex.Code);
    }

    [Theory]
    [InlineData(0.0, 360.0, 0.0)]
    [InlineData(-90.0, 270.0, 0.0)]
    [InlineData(450.0, 90.0, 0.0)]
    [InlineData(10.0, 350.0, 20.0)]
    [InlineData(90.0, 90.0, 0.0)]
    public void AngularDifferenceDegrees_HandlesWraparoundCorrectly(double a, double b, double expectedDiff)
    {
        Assert.Equal(expectedDiff, EtabsGateway.AngularDifferenceDegrees(a, b), 9);
    }

    [Fact]
    public void BuildFrameLocalAxesWriteResult_DetectsCanonicalizedConnectivityAndDocumentsOapiLimitation()
    {
        var result = EtabsGateway.BuildFrameLocalAxesWriteResult(
            frameName: "C1",
            requestedAngleDegrees: -90.0,
            readbackAngleDegrees: 270.0,
            readbackIsAdvanced: false,
            readbackPointI: "P_BOT",
            readbackPointJ: "P_TOP",
            expectedPointI: "P_TOP",
            expectedPointJ: "P_BOT");

        Assert.True(result.Verified);
        Assert.True(result.ConnectivityWasCanonicalized);
        Assert.False(result.AdvancedAxesSupportedInOapi);
        Assert.Contains("GetLocalAxesAdvanced", result.AdvancedAxesLimitationNote);
        Assert.Contains("SetLocalAxesAdvanced", result.AdvancedAxesLimitationNote);
        Assert.Contains(result.Notices, n => n.Contains("canonicalized", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildFrameLocalAxesWriteResult_ReportsUnflippedConnectivityAndAngleMismatch()
    {
        var unflipped = EtabsGateway.BuildFrameLocalAxesWriteResult(
            frameName: "B1",
            requestedAngleDegrees: 45.0,
            readbackAngleDegrees: 45.0,
            readbackIsAdvanced: false,
            readbackPointI: "P1",
            readbackPointJ: "P2",
            expectedPointI: "P1",
            expectedPointJ: "P2");

        Assert.True(unflipped.Verified);
        Assert.False(unflipped.ConnectivityWasCanonicalized);

        var mismatched = EtabsGateway.BuildFrameLocalAxesWriteResult(
            frameName: "B1",
            requestedAngleDegrees: 45.0,
            readbackAngleDegrees: 0.0,
            readbackIsAdvanced: false,
            readbackPointI: "P1",
            readbackPointJ: "P2");

        Assert.False(mismatched.Verified);
        Assert.Null(mismatched.ConnectivityWasCanonicalized);
        Assert.Contains(mismatched.Notices, n => n.Contains("differed", StringComparison.OrdinalIgnoreCase));
    }

    // -------------------------------------------------------------------------
    // P0-08: Material Engineering Properties & Unit Conversions
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(eForce.kN, eLength.m, eTemperature.C)]
    [InlineData(eForce.N, eLength.mm, eTemperature.C)]
    [InlineData(eForce.kip, eLength.ft, eTemperature.F)]
    [InlineData(eForce.lb, eLength.inch, eTemperature.F)]
    public void MaterialUnitConversions_RoundTripAccuratelyAcrossUnitSystems(
        eForce force, eLength length, eTemperature temperature)
    {
        const double canonicalE = 28_000_000.0; // 28,000 MPa in kN/m²
        const double canonicalW = 24.0;         // 24 kN/m³
        const double canonicalM = canonicalW / EtabsGateway.StandardGravityMetersPerSecondSquared;
        const double canonicalAlpha = 1.17e-5;  // 1/°C

        var modelE = FromCanonicalStress(canonicalE, force, length);
        var modelW = EtabsGateway.FromCanonicalUnitWeight(canonicalW, force, length);
        var modelM = EtabsGateway.FromCanonicalMassDensity(canonicalM, force, length);
        var modelAlpha = FromCanonicalThermalCoefficient(canonicalAlpha, temperature);

        Assert.Equal(canonicalE, CanonicalForcePerArea(modelE, force, length).Value, 5);
        Assert.Equal(canonicalW, EtabsGateway.ToCanonicalUnitWeight(modelW, force, length), 9);
        Assert.Equal(canonicalM, EtabsGateway.ToCanonicalMassDensity(modelM, force, length), 9);
        Assert.Equal(canonicalAlpha, EtabsGateway.ToCanonicalThermalCoefficient(modelAlpha, temperature), 12);
    }

    [Fact]
    public void MaterialUnitConversions_ExactPhysicalValuesForNmmAndKipFt()
    {
        // 24 kN/m³ in N/mm³ = 2.4e-5 N/mm³
        var wNmm = EtabsGateway.FromCanonicalUnitWeight(24.0, eForce.N, eLength.mm);
        Assert.Equal(2.4e-5, wNmm, 12);

        // 24 / 9.80665 kN·s²/m⁴ in N·s²/mm⁴ = (2.4e-5) / 9806.65
        var expectedMNmm = 2.4e-5 / 9806.65;
        var mNmm = EtabsGateway.FromCanonicalMassDensity(24.0 / 9.80665, eForce.N, eLength.mm);
        Assert.Equal(expectedMNmm, mNmm, 15);

        // 0.150 kip/ft³ (150 pcf) -> ~23.56312 kN/m³
        var wCanonicalFromKipFt = EtabsGateway.ToCanonicalUnitWeight(0.150, eForce.kip, eLength.ft);
        Assert.InRange(wCanonicalFromKipFt, 23.56, 23.57);

        // Mass density in kip·s²/ft⁴ = 0.150 / (9.80665 / 0.3048) -> W_canonical / 9.80665
        var gFtPerS2 = 9.80665 / 0.3048;
        var mCanonicalFromKipFt = EtabsGateway.ToCanonicalMassDensity(0.150 / gFtPerS2, eForce.kip, eLength.ft);
        Assert.Equal(wCanonicalFromKipFt / 9.80665, mCanonicalFromKipFt, 10);
    }

    [Fact]
    public void PrepareMaterialWrite_ValidConcreteSteelAndRebarRequests()
    {
        var concreteReq = new MaterialEngineeringWriteRequest(
            Name: "C35",
            MaterialType: "Concrete",
            ElasticModulusKnPerM2: 27_805_575.0,
            PoissonRatio: 0.2,
            ThermalCoeffPerC: 9.9e-6,
            UnitWeightKnPerM3: 24.5,
            ConcreteFcKnPerM2: 35_000.0,
            IsLightweight: false,
            FcsFactor: 1.0);

        var concrete = EtabsGateway.PrepareMaterialWrite(concreteReq);
        Assert.Equal(eMatType.Concrete, concrete.MaterialType);
        Assert.Equal(1, concrete.WeightMassOption);
        Assert.Equal(35_000.0, concrete.ConcreteFc);
        Assert.Equal(24.5 / EtabsGateway.StandardGravityMetersPerSecondSquared, concrete.MassDensity, 10);

        var steelReq = new MaterialEngineeringWriteRequest(
            Name: "S355",
            MaterialType: "Steel",
            ElasticModulusKnPerM2: 210_000_000.0,
            PoissonRatio: 0.3,
            ThermalCoeffPerC: 1.2e-5,
            MassDensityKnS2PerM4: 7.85,
            SteelFyKnPerM2: 355_000.0,
            SteelFuKnPerM2: 490_000.0);

        var steel = EtabsGateway.PrepareMaterialWrite(steelReq);
        Assert.Equal(eMatType.Steel, steel.MaterialType);
        Assert.Equal(2, steel.WeightMassOption);
        Assert.Equal(7.85 * EtabsGateway.StandardGravityMetersPerSecondSquared, steel.UnitWeight, 10);
        Assert.Equal(355_000.0, steel.SteelEFy);
        Assert.Equal(490_000.0, steel.SteelEFu);

        var rebarReq = new MaterialEngineeringWriteRequest(
            Name: "B500B",
            MaterialType: "Rebar",
            ElasticModulusKnPerM2: 200_000_000.0,
            PoissonRatio: 0.3,
            ThermalCoeffPerC: 1.17e-5,
            UnitWeightKnPerM3: 77.0,
            RebarFyKnPerM2: 500_000.0,
            RebarFuKnPerM2: 540_000.0,
            RebarEFyKnPerM2: 550_000.0,
            RebarEFuKnPerM2: 594_000.0);

        var rebar = EtabsGateway.PrepareMaterialWrite(rebarReq);
        Assert.Equal(eMatType.Rebar, rebar.MaterialType);
        Assert.Equal(500_000.0, rebar.RebarFy);
        Assert.Equal(550_000.0, rebar.RebarEFy);
    }

    [Fact]
    public void PrepareMaterialWrite_RejectsMissingRequiredEngineeringInputsAndInvalidValues()
    {
        // Missing fc' for Concrete (never silently substitute ETABS default)
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("C30", "Concrete", 25_000_000, 0.2, 1e-5, UnitWeightKnPerM3: 24.0)));

        // Missing Fy/Fu for Steel
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("S275", "Steel", 210_000_000, 0.3, 1.2e-5, UnitWeightKnPerM3: 77.0)));

        // Missing Fy/Fu for Rebar
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("R420", "Rebar", 200_000_000, 0.3, 1.17e-5, UnitWeightKnPerM3: 77.0)));

        // Missing both UnitWeight and MassDensity
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("C30", "Concrete", 25_000_000, 0.2, 1e-5, ConcreteFcKnPerM2: 30_000)));

        // Non-positive E, NaN, Infinity
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("C30", "Concrete", 0, 0.2, 1e-5, UnitWeightKnPerM3: 24.0, ConcreteFcKnPerM2: 30_000)));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("C30", "Concrete", double.NaN, 0.2, 1e-5, UnitWeightKnPerM3: 24.0, ConcreteFcKnPerM2: 30_000)));

        // Invalid Poisson ratio (>= 0.5 or < 0)
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("C30", "Concrete", 25_000_000, 0.5, 1e-5, UnitWeightKnPerM3: 24.0, ConcreteFcKnPerM2: 30_000)));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("C30", "Concrete", 25_000_000, -0.1, 1e-5, UnitWeightKnPerM3: 24.0, ConcreteFcKnPerM2: 30_000)));

        // Fu < Fy
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("S355", "Steel", 210_000_000, 0.3, 1.2e-5, UnitWeightKnPerM3: 77.0, SteelFyKnPerM2: 400_000, SteelFuKnPerM2: 350_000)));

        // Numeric enum string rejected
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest("C30", "2", 25_000_000, 0.2, 1e-5, UnitWeightKnPerM3: 24.0, ConcreteFcKnPerM2: 30_000)));

        // Invalid concrete stress-strain (StrainUltimate <= StrainAtFc)
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.PrepareMaterialWrite(
            new MaterialEngineeringWriteRequest(
                "C30", "Concrete", 25_000_000, 0.2, 1e-5, UnitWeightKnPerM3: 24.0, ConcreteFcKnPerM2: 30_000,
                ConcreteStressStrainParams: new ConcreteStressStrainParameters(2, 4, 0.005, 0.002, -0.1))));
    }

    [Fact]
    public void BuildMaterialWriteResult_VerifiesReadbackAndFlagsDiscrepancies()
    {
        var prepared = EtabsGateway.PrepareMaterialWrite(new MaterialEngineeringWriteRequest(
            Name: "C40",
            MaterialType: "Concrete",
            ElasticModulusKnPerM2: 30_000_000,
            PoissonRatio: 0.2,
            ThermalCoeffPerC: 1e-5,
            UnitWeightKnPerM3: 24.0,
            ConcreteFcKnPerM2: 40_000));

        var ok = EtabsGateway.BuildMaterialWriteResult(prepared.ExpectedCanonical, prepared.ExpectedCanonical, prepared.Notices);
        Assert.True(ok.Verified);
        Assert.Empty(ok.Notices);

        var driftedReadback = prepared.ExpectedCanonical with { ConcreteFc = 27_579.0 }; // 4000Psi default!
        var bad = EtabsGateway.BuildMaterialWriteResult(prepared.ExpectedCanonical, driftedReadback, prepared.Notices);
        Assert.False(bad.Verified);
        Assert.Contains(bad.Notices, n => n.Contains("ConcreteFc", StringComparison.Ordinal));
    }
}
