using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

public sealed class Phase4FoundationAndShellsTests
{
    // =========================================================================
    // 1. Dimensional Unit Conversion Tests (F/L, F/L^2, F/L^3, F*L/rad)
    // =========================================================================

    [Theory]
    [InlineData(eUnits.kN_m_C, 1500.0, 1500.0)]
    [InlineData(eUnits.N_mm_C, 1500.0, 1500.0)]                  // 1 N/mm == 1 kN/m
    [InlineData(eUnits.N_m_C, 1_500_000.0, 1500.0)]              // 1000 N/m == 1 kN/m
    [InlineData(eUnits.kip_ft_F, 100.0, 1459.3902937206365)]     // 100 * 4.4482216152605 / 0.3048
    [InlineData(eUnits.lb_in_F, 1000.0, 175.12683524647637)]     // 1000 * 0.0044482216152605 / 0.0254
    public void ForcePerLength_Conversions_RoundTripAcrossUnitSystems(
        eUnits unitSystem,
        double modelValue,
        double expectedKnPerM)
    {
        var (force, length, _) = EtabsGateway.GetUnitComponents(unitSystem);

        var canonical = EtabsGateway.ToCanonicalForcePerLength(modelValue, force, length);
        Assert.Equal("kN/m", canonical.Unit);
        Assert.Equal(expectedKnPerM, canonical.Value, precision: 6);

        var roundTripped = EtabsGateway.FromCanonicalForcePerLength(canonical.Value, force, length);
        Assert.Equal(modelValue, roundTripped, precision: 6);
    }

    [Theory]
    [InlineData(eUnits.kN_m_C, 250.0, 250.0)]
    [InlineData(eUnits.N_mm_C, 0.25, 250.0)]                     // 0.25 MPa == 250 kN/m2
    [InlineData(eUnits.N_m_C, 250_000.0, 250.0)]                 // 250,000 Pa == 250 kN/m2
    [InlineData(eUnits.kip_ft_F, 1.0, 47.88025898033584)]        // 1 ksf
    [InlineData(eUnits.lb_in_F, 100.0, 689.4757293168361)]       // 100 psi
    public void ForcePerArea_Conversions_RoundTripAcrossUnitSystems(
        eUnits unitSystem,
        double modelValue,
        double expectedKnPerM2)
    {
        var (force, length, _) = EtabsGateway.GetUnitComponents(unitSystem);

        var canonical = EtabsGateway.ToCanonicalForcePerArea(modelValue, force, length);
        Assert.Equal("kN/m2", canonical.Unit);
        Assert.Equal(expectedKnPerM2, canonical.Value, precision: 6);

        var roundTripped = EtabsGateway.FromCanonicalForcePerArea(canonical.Value, force, length);
        Assert.Equal(modelValue, roundTripped, precision: 6);
    }

    [Theory]
    [InlineData(eUnits.kN_m_C, 20_000.0, 20_000.0)]
    [InlineData(eUnits.N_mm_C, 0.02, 20_000.0)]                  // 0.02 N/mm3 == 20,000 kN/m3
    [InlineData(eUnits.N_m_C, 20_000_000.0, 20_000.0)]           // 20e6 N/m3 == 20,000 kN/m3
    [InlineData(eUnits.kip_ft_F, 100.0, 15_708.74638462462)]     // 100 kip/ft3
    [InlineData(eUnits.lb_in_F, 100.0, 27_144.713752631343)]     // 100 pci (classic soil ks check)
    public void ForcePerVolume_SubgradeModulus_RoundTripsAcrossUnitSystems(
        eUnits unitSystem,
        double modelValue,
        double expectedKnPerM3)
    {
        var (force, length, _) = EtabsGateway.GetUnitComponents(unitSystem);

        var canonical = EtabsGateway.ToCanonicalForcePerVolume(modelValue, force, length);
        Assert.Equal("kN/m3", canonical.Unit);
        Assert.Equal(expectedKnPerM3, canonical.Value, precision: 5);

        var roundTripped = EtabsGateway.FromCanonicalForcePerVolume(canonical.Value, force, length);
        Assert.Equal(modelValue, roundTripped, precision: 6);
    }

    [Theory]
    [InlineData(eUnits.kN_m_C, 5000.0, 5000.0)]
    [InlineData(eUnits.N_mm_C, 5_000_000_000.0, 5000.0)]         // 1e6 N-mm/rad == 1 kN-m/rad
    [InlineData(eUnits.N_m_C, 5_000_000.0, 5000.0)]              // 1000 N-m/rad == 1 kN-m/rad
    [InlineData(eUnits.kip_ft_F, 1000.0, 1355.8179483314004)]    // 1000 kip-ft/rad
    [InlineData(eUnits.lb_in_F, 10_000.0, 1.129848290276167)]    // 10,000 lb-in/rad
    public void MomentPerRadian_RotationalSpring_RoundTripsAcrossUnitSystems(
        eUnits unitSystem,
        double modelValue,
        double expectedKnMPerRad)
    {
        var (force, length, _) = EtabsGateway.GetUnitComponents(unitSystem);

        var canonical = EtabsGateway.ToCanonicalMomentPerRadian(modelValue, force, length);
        Assert.Equal("kN-m/rad", canonical.Unit);
        Assert.Equal(expectedKnMPerRad, canonical.Value, precision: 6);

        var roundTripped = EtabsGateway.FromCanonicalMomentPerRadian(canonical.Value, force, length);
        Assert.Equal(modelValue, roundTripped, precision: 5);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void UnitConversions_RejectNonFiniteValues(double badValue)
    {
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ToCanonicalForcePerLength(badValue, eForce.kN, eLength.m));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.FromCanonicalForcePerLength(badValue, eForce.kN, eLength.m));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ToCanonicalForcePerArea(badValue, eForce.kN, eLength.m));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.FromCanonicalForcePerArea(badValue, eForce.kN, eLength.m));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ToCanonicalForcePerVolume(badValue, eForce.kN, eLength.m));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.FromCanonicalForcePerVolume(badValue, eForce.kN, eLength.m));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ToCanonicalMomentPerRadian(badValue, eForce.kN, eLength.m));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.FromCanonicalMomentPerRadian(badValue, eForce.kN, eLength.m));
    }

    [Fact]
    public void GetUnitComponents_RejectsUnsupportedUnitSystem()
    {
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.GetUnitComponents((eUnits)999));
        Assert.Equal(ErrorCode.InvalidUnits, ex.Code);
    }

    // =========================================================================
    // 2. Spring Request Validation Tests (Negative Stiffness, NaN/Inf, Names)
    // =========================================================================

    [Fact]
    public void ValidateAreaSpringRequest_AcceptsValidCompressionOnlyRequest()
    {
        var req = new AreaSpringPropertyRequest(
            Name: "SoilMat_Ks20000",
            U1KnPerM3: 2000.0,
            U2KnPerM3: 2000.0,
            U3KnPerM3: 20_000.0,
            NonlinearOption3: AreaSpringNonlinearOption.CompressionOnly);

        EtabsGateway.ValidateAreaSpringRequest(req);
    }

    [Theory]
    [InlineData("", 100, 100, 20000, ErrorCode.InvalidIdentifier)]
    [InlineData("   ", 100, 100, 20000, ErrorCode.InvalidIdentifier)]
    [InlineData("S1", -1, 100, 20000, ErrorCode.ChangeSetInvalid)]
    [InlineData("S1", 100, -0.01, 20000, ErrorCode.ChangeSetInvalid)]
    [InlineData("S1", 100, 100, -500, ErrorCode.ChangeSetInvalid)]
    [InlineData("S1", double.NaN, 100, 20000, ErrorCode.ChangeSetInvalid)]
    [InlineData("S1", 100, double.PositiveInfinity, 20000, ErrorCode.ChangeSetInvalid)]
    public void ValidateAreaSpringRequest_RejectsInvalidInputs(
        string name, double u1, double u2, double u3, ErrorCode expectedCode)
    {
        var req = new AreaSpringPropertyRequest(name, u1, u2, u3);
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAreaSpringRequest(req));
        Assert.Equal(expectedCode, ex.Code);
    }

    [Fact]
    public void ValidateAreaSpringRequest_RejectsInvalidNonlinearOptionAndSpringOption()
    {
        var badNonlin = new AreaSpringPropertyRequest("S1", 0, 0, 10000, (AreaSpringNonlinearOption)42);
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAreaSpringRequest(badNonlin)).Code);

        var badSpringOpt = new AreaSpringPropertyRequest("S1", 0, 0, 10000, SpringOption: 0);
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAreaSpringRequest(badSpringOpt)).Code);
    }

    [Fact]
    public void ValidatePointSpringRequest_RejectsNegativeOrNonFiniteStiffness()
    {
        var valid = new PointSpringPropertyRequest("PileSpring", 5000, 5000, 250_000, 1000, 1000, 500, "Global");
        EtabsGateway.ValidatePointSpringRequest(valid);

        var negUz = valid with { UzKnPerM = -10 };
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidatePointSpringRequest(negUz)).Code);

        var nanRx = valid with { RxKnMPerRad = double.NaN };
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidatePointSpringRequest(nanRx)).Code);

        var infRz = valid with { RzKnMPerRad = double.PositiveInfinity };
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidatePointSpringRequest(infRz)).Code);
    }

    [Fact]
    public void ValidateDirectPointSpringRequest_RejectsNegativeStiffnessAndBlankPoint()
    {
        var valid = new DirectPointSpringRequest("P1", 1000, 1000, 50000, 0, 0, 0);
        EtabsGateway.ValidateDirectPointSpringRequest(valid);

        Assert.Equal(ErrorCode.InvalidIdentifier, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateDirectPointSpringRequest(valid with { PointName = " " })).Code);
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateDirectPointSpringRequest(valid with { U3KnPerM = -1 })).Code);
    }

    // =========================================================================
    // 3. Area Opening Polygon Validation & Winding Tests (P0-04 / GAP-09)
    // =========================================================================

    [Fact]
    public void ValidateOpeningPolygon_HorizontalCcwRectangle_ReturnsValidAndCcw()
    {
        Point3D[] rect =
        [
            new(1.0, 1.0, 3.5),
            new(4.0, 1.0, 3.5),
            new(4.0, 3.0, 3.5),
            new(1.0, 3.0, 3.5)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(rect);
        Assert.True(result.IsValid);
        Assert.True(result.IsPlanar);
        Assert.True(result.IsCounterClockwise);
        Assert.Equal(6.0, result.AreaSquareMeters, precision: 9);
        Assert.Null(result.FailureReason);
    }

    [Fact]
    public void NormalizeOpeningPolygon_ClockwiseRectangle_ReversesToCcw()
    {
        Point3D[] cwRect =
        [
            new(1.0, 1.0, 3.5),
            new(1.0, 3.0, 3.5),
            new(4.0, 3.0, 3.5),
            new(4.0, 1.0, 3.5)
        ];

        var preCheck = EtabsGateway.ValidateOpeningPolygon(cwRect);
        Assert.True(preCheck.IsValid);
        Assert.False(preCheck.IsCounterClockwise);

        var (normalized, validation) = EtabsGateway.NormalizeOpeningPolygon(cwRect, enforceCounterClockwise: true);
        Assert.True(validation.IsValid);
        Assert.True(validation.IsCounterClockwise);
        Assert.Equal(6.0, validation.AreaSquareMeters, precision: 9);
        Assert.Equal(cwRect[3], normalized[0]);
        Assert.Equal(cwRect[0], normalized[3]);
    }

    [Fact]
    public void ValidateOpeningPolygon_VerticalWallOpening_IsValidWithExactArea()
    {
        // 2m wide x 2.5m tall door opening in a wall on plane Y = 5.0m
        Point3D[] wallOpening =
        [
            new(1.0, 5.0, 0.0),
            new(3.0, 5.0, 0.0),
            new(3.0, 5.0, 2.5),
            new(1.0, 5.0, 2.5)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(wallOpening);
        Assert.True(result.IsValid);
        Assert.True(result.IsPlanar);
        Assert.Equal(5.0, result.AreaSquareMeters, precision: 9);
    }

    [Fact]
    public void ValidateOpeningPolygon_NonConvexLShape_IsValidWithExactNetArea()
    {
        // 4x4 square minus 2x2 corner = 12 m2
        Point3D[] lShape =
        [
            new(0, 0, 0),
            new(4, 0, 0),
            new(4, 2, 0),
            new(2, 2, 0),
            new(2, 4, 0),
            new(0, 4, 0)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(lShape);
        Assert.True(result.IsValid);
        Assert.True(result.IsCounterClockwise);
        Assert.Equal(12.0, result.AreaSquareMeters, precision: 9);
    }

    [Fact]
    public void ValidateOpeningPolygon_RejectsFewerThanThreeVertices()
    {
        Assert.False(EtabsGateway.ValidateOpeningPolygon([]).IsValid);
        Assert.False(EtabsGateway.ValidateOpeningPolygon([new(0, 0, 0), new(1, 0, 0)]).IsValid);
    }

    [Fact]
    public void ValidateOpeningPolygon_RejectsCollinearDegeneratePolygon()
    {
        Point3D[] collinear =
        [
            new(0, 0, 0),
            new(2, 2, 0),
            new(5, 5, 0)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(collinear);
        Assert.False(result.IsValid);
        Assert.Contains("collinear", result.FailureReason, StringComparison.OrdinalIgnoreCase);

        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.NormalizeOpeningPolygon(collinear));
        Assert.Equal(ErrorCode.ChangeSetInvalid, ex.Code);
    }

    [Fact]
    public void ValidateOpeningPolygon_RejectsCoincidentConsecutiveVertices()
    {
        Point3D[] duplicate =
        [
            new(0, 0, 0),
            new(2, 0, 0),
            new(2, 0, 0),
            new(2, 2, 0)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(duplicate);
        Assert.False(result.IsValid);
        Assert.Contains("coincident", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateOpeningPolygon_RejectsNonFiniteCoordinates()
    {
        Point3D[] bad =
        [
            new(0, 0, 0),
            new(double.NaN, 0, 0),
            new(1, 1, 0)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(bad);
        Assert.False(result.IsValid);
        Assert.Contains("non-finite", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateOpeningPolygon_RejectsNonPlanarPolygon()
    {
        Point3D[] warped =
        [
            new(0, 0, 0),
            new(4, 0, 0),
            new(4, 4, 0.5),
            new(0, 4, 0)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(warped);
        Assert.False(result.IsValid);
        Assert.False(result.IsPlanar);
        Assert.Contains("deviates", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateOpeningPolygon_RejectsSelfIntersectingBowtiePolygon()
    {
        Point3D[] bowtie =
        [
            new(0, 0, 0),
            new(4, 4, 0),
            new(4, 0, 0),
            new(0, 4, 0)
        ];

        var result = EtabsGateway.ValidateOpeningPolygon(bowtie);
        Assert.False(result.IsValid);
        Assert.Contains("self-intersect", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    // =========================================================================
    // 4. DatabaseTables Parsing & Building Tests (Area Springs & Auto-Mesh)
    // =========================================================================

    [Fact]
    public void ParseAreaSpringNonlinearOptionsFromTable_ReadsAllThreeOptionsAccurately()
    {
        string[] fields = ["Name", "StiffOpt", "StiffU1", "StiffU2", "StiffU3", "NonlinOpt3"];
        string[] data =
        [
            "SpringLin", "User", "1000", "1000", "20000", "None",
            "SpringComp", "User", "2000", "2000", "25000", "Compression Only",
            "SpringTens", "User", "500", "500", "10000", "Tension Only"
        ];

        var map = EtabsGateway.ParseAreaSpringNonlinearOptionsFromTable(fields, 3, data);
        Assert.Equal(AreaSpringNonlinearOption.None, map["SpringLin"]);
        Assert.Equal(AreaSpringNonlinearOption.CompressionOnly, map["SpringComp"]);
        Assert.Equal(AreaSpringNonlinearOption.TensionOnly, map["SpringTens"]);
    }

    [Fact]
    public void ParseAreaSpringNonlinearOptionToken_RejectsUnknownValue()
    {
        var ex = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ParseAreaSpringNonlinearOptionToken("BilinearPlastic"));
        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
    }

    [Fact]
    public void FloorAutoMeshTable_RoundTripUpsertAndUnitConversion()
    {
        string[] fields = ["Story", "Label", "UniqueName", "MeshOption", "N1", "N2", "AtBeams", "AtWalls", "AtGrids", "Submesh", "SubmeshSize", "Restraints"];
        string[] existing =
        [
            "Story1", "F1", "101", "Default", "", "", "Yes", "Yes", "Yes", "Yes", "1000", "No",
            "Story1", "F2", "102", "No Auto Meshing", "", "", "No", "No", "No", "No", "", "No"
        ];

        // Model is in mm; update F1 ("101") to 0.5m submesh (= 500 mm) and add F3 ("103")
        var updates = new[]
        {
            new FloorAutoMeshOption("101", "Auto Cookie Cut", N1: 4, N2: 4, AtBeams: true, AtWalls: true, AtGrids: false, Submesh: true, SubmeshSizeMeters: 0.5, Restraints: true),
            new FloorAutoMeshOption("103", "Rectangular", N1: 6, N2: 8, Submesh: true, SubmeshSizeMeters: 0.75)
        };

        var (count, flat) = EtabsGateway.BuildFloorAutoMeshTableUpdate(fields, 2, existing, updates, eLength.mm);
        Assert.Equal(3, count);

        var parsed = EtabsGateway.ParseFloorAutoMeshTable(fields, count, flat, eLength.mm);
        Assert.Equal(3, parsed.Count);

        var f1 = parsed.Single(x => x.UniqueName == "101");
        Assert.Equal("Auto Cookie Cut", f1.MeshOption);
        Assert.Equal(4, f1.N1);
        Assert.Equal(4, f1.N2);
        Assert.True(f1.AtBeams);
        Assert.False(f1.AtGrids);
        Assert.True(f1.Restraints);
        Assert.NotNull(f1.SubmeshSizeMeters);
        Assert.Equal(0.5, f1.SubmeshSizeMeters!.Value, precision: 9);
        Assert.Equal("Story1", f1.Story); // Preserved existing read-only context

        var f2 = parsed.Single(x => x.UniqueName == "102");
        Assert.Equal("No Auto Meshing", f2.MeshOption); // Untouched row preserved

        var f3 = parsed.Single(x => x.UniqueName == "103");
        Assert.Equal("Rectangular", f3.MeshOption);
        Assert.Equal(6, f3.N1);
        Assert.Equal(8, f3.N2);
        Assert.Equal(0.75, f3.SubmeshSizeMeters!.Value, precision: 9);
    }

    [Fact]
    public void WallAutoMeshTable_RoundTripUpsert()
    {
        string[] fields = ["Story", "Label", "UniqueName", "MeshOption", "Nv", "Nh", "Restraints"];
        string[] existing = ["Story1", "W1", "201", "Default", "4", "4", "No"];

        var updates = new[]
        {
            new WallAutoMeshOption("201", "Auto Rectangular", Nv: 6, Nh: 8, Restraints: true),
            new WallAutoMeshOption("202", "No Auto Meshing")
        };

        var (count, flat) = EtabsGateway.BuildWallAutoMeshTableUpdate(fields, 1, existing, updates);
        Assert.Equal(2, count);

        var parsed = EtabsGateway.ParseWallAutoMeshTable(fields, count, flat);
        var w1 = parsed.Single(x => x.UniqueName == "201");
        Assert.Equal("Auto Rectangular", w1.MeshOption);
        Assert.Equal(6, w1.Nv);
        Assert.Equal(8, w1.Nh);
        Assert.True(w1.Restraints);

        var w2 = parsed.Single(x => x.UniqueName == "202");
        Assert.Equal("No Auto Meshing", w2.MeshOption);
    }

    [Fact]
    public void GlobalFloorAutoMeshTable_RoundTripWithFootUnits()
    {
        string[] fields = ["MeshOpt", "Localized", "MergeJoints", "MaxMeshSize"];
        string[] existing = ["General", "Yes", "Yes", "4.101049868766404"];

        var settings = new GlobalFloorAutoMeshSettings("General", Localized: true, MergeJoints: false, MaxMeshSizeMeters: 1.5);
        var (count, flat) = EtabsGateway.BuildGlobalFloorAutoMeshTableUpdate(fields, 1, existing, settings, eLength.ft);
        Assert.Equal(1, count);

        var parsed = EtabsGateway.ParseGlobalFloorAutoMeshTable(fields, count, flat, eLength.ft);
        Assert.Equal("General", parsed.MeshOption);
        Assert.True(parsed.Localized);
        Assert.False(parsed.MergeJoints);
        Assert.Equal(1.5, parsed.MaxMeshSizeMeters, precision: 9);
    }

    [Fact]
    public void ValidateDatabaseTableApplyResult_FailsClosedOnErrorsAndPassesOnWarnings()
    {
        var okWithWarn = new DatabaseTableApplyResult(0, 0, 2, 1, "Minor warning");
        EtabsGateway.ValidateDatabaseTableApplyResult(EtabsGateway.FloorAutoMeshTableKey, 0, okWithWarn);

        var fatal = new DatabaseTableApplyResult(1, 0, 0, 0, "Invalid UniqueName");
        var exFatal = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateDatabaseTableApplyResult(EtabsGateway.FloorAutoMeshTableKey, 0, fatal));
        Assert.Equal(ErrorCode.ApiCallFailed, exFatal.Code);
        Assert.Contains("Invalid UniqueName", exFatal.Message);

        var nonZeroRc = new DatabaseTableApplyResult(0, 0, 0, 0, "Table rejected");
        Assert.Equal(ErrorCode.ApiCallFailed, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateDatabaseTableApplyResult(EtabsGateway.FloorAutoMeshTableKey, 1, nonZeroRc)).Code);
    }

    [Fact]
    public void AutoMeshValidation_RejectsNonPositiveCountsAndSizes()
    {
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateFloorAutoMeshOption(new FloorAutoMeshOption("101", "Rectangular", N1: 0))).Code);
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateFloorAutoMeshOption(new FloorAutoMeshOption("101", "General", SubmeshSizeMeters: -0.5))).Code);
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateWallAutoMeshOption(new WallAutoMeshOption("201", "Rectangular", Nv: -2))).Code);
        Assert.Equal(ErrorCode.ChangeSetInvalid, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateGlobalFloorAutoMeshSettings(new GlobalFloorAutoMeshSettings("General", true, true, 0))).Code);
    }

    // =========================================================================
    // 5. Area Stiffness Modifiers & Gateway Conformance (GAP-12 / GAP-13)
    // =========================================================================

    [Fact]
    public void MapAreaStiffnessModifiers_PreservesExact10ElementEtabsOrdering()
    {
        double[] raw = [0.51, 0.52, 0.53, 0.54, 0.55, 0.56, 0.57, 0.58, 0.59, 0.60];
        var mods = EtabsGateway.MapAreaStiffnessModifiers(raw);

        Assert.Equal(0.51, mods.F11);
        Assert.Equal(0.52, mods.F22);
        Assert.Equal(0.53, mods.F12);
        Assert.Equal(0.54, mods.M11);
        Assert.Equal(0.55, mods.M22);
        Assert.Equal(0.56, mods.M12);
        Assert.Equal(0.57, mods.V13);
        Assert.Equal(0.58, mods.V23);
        Assert.Equal(0.59, mods.Mass);
        Assert.Equal(0.60, mods.Weight);
    }

    [Fact]
    public void MapAreaStiffnessModifiers_RejectsWrongLengthOrNonFinite()
    {
        Assert.Equal(ErrorCode.ApiCallFailed, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.MapAreaStiffnessModifiers(null)).Code);
        Assert.Equal(ErrorCode.ApiCallFailed, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.MapAreaStiffnessModifiers([1, 1, 1, 1, 1, 1, 1, 1])).Code);
        Assert.Equal(ErrorCode.ApiCallFailed, Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.MapAreaStiffnessModifiers([1, 1, 1, double.NaN, 1, 1, 1, 1, 1, 1])).Code);
    }

    [Fact]
    public void EtabsGateway_ImplementsIEtabsFoundationGateway()
    {
        Assert.True(typeof(IEtabsFoundationGateway).IsAssignableFrom(typeof(EtabsGateway)));
    }
}
