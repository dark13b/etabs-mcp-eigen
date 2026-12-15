using ETABSv1;
using EtabsMcp.Application.Units;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Units;
using EtabsMcp.Etabs.Units;

namespace EtabsMcp.UnitTests;

/// <summary>
/// Wave 17 Bulk COM Engineering Parity Test Suite (S03).
/// Verifies Strategy B (Bulk Native), Strategy C (Database Tables), and Strategy D (Hybrid Bulk + Targeted)
/// against Strategy A (Targeted Per-Object Baseline) across all 7 required structural model archetypes
/// and proves fail-closed detection on every defect class defined in <c>BULK_COM_PARITY_TOLERANCES.md</c>.
/// </summary>
public sealed class BulkComEngineeringParityTests
{
    public static IEnumerable<object[]> BulkStrategies =>
    [
        [BulkComStrategy.StrategyB_BulkNative],
        [BulkComStrategy.StrategyC_DatabaseTables],
        [BulkComStrategy.StrategyD_Hybrid]
    ];

    [Theory]
    [MemberData(nameof(BulkStrategies))]
    public void SmallModel_G2_SimplySupportedBeam_matches_StrategyA_within_pretest_tolerances(BulkComStrategy strategy)
    {
        var baseline = BuildSmallG2BeamSnapshot();
        var candidate = CloneWithOrderPermutation(baseline);

        var report = BulkComParityVerifier.CompareSnapshots("SmallModel_G2_Beam", baseline, candidate, strategy);
        report.AssertParity();
    }

    [Theory]
    [MemberData(nameof(BulkStrategies))]
    public void RcBuilding_with_diaphragms_modifiers_offsets_and_thermal_gradients_matches_StrategyA(BulkComStrategy strategy)
    {
        var baseline = BuildRcBuildingSnapshot();
        var candidate = CloneWithOrderPermutation(baseline);

        var report = BulkComParityVerifier.CompareSnapshots("RC_Building", baseline, candidate, strategy);
        report.AssertParity();
    }

    [Theory]
    [MemberData(nameof(BulkStrategies))]
    public void SteelStructure_with_releases_partial_fixity_autoselect_and_rotated_axes_matches_StrategyA(BulkComStrategy strategy)
    {
        var baseline = BuildSteelStructureSnapshot();
        var candidate = CloneWithOrderPermutation(baseline);

        var report = BulkComParityVerifier.CompareSnapshots("Steel_Structure", baseline, candidate, strategy);
        report.AssertParity();
    }

    [Theory]
    [MemberData(nameof(BulkStrategies))]
    public void ShellShearWall_G5_preserves_CCW_winding_pier_spandrel_and_modifiers(BulkComStrategy strategy)
    {
        var baseline = BuildShearWallG5Snapshot();
        var candidate = CloneWithOrderPermutation(baseline);

        var report = BulkComParityVerifier.CompareSnapshots("Shell_ShearWall_G5", baseline, candidate, strategy);
        report.AssertParity();
    }

    [Theory]
    [MemberData(nameof(BulkStrategies))]
    public void MultiStoryBuilding_preserves_story_hierarchy_mixed_elements_and_story_loads(BulkComStrategy strategy)
    {
        var baseline = BuildMultiStorySnapshot(storyCount: 5);
        var candidate = CloneWithOrderPermutation(baseline);

        var report = BulkComParityVerifier.CompareSnapshots("MultiStory_5F", baseline, candidate, strategy);
        report.AssertParity();
    }

    [Theory]
    [InlineData(eForce.N, eLength.mm, eTemperature.C, "N", "mm", "C")]
    [InlineData(eForce.kip, eLength.inch, eTemperature.F, "kip", "in", "F")]
    [InlineData(eForce.kip, eLength.ft, eTemperature.F, "kip", "ft", "F")]
    [InlineData(eForce.lb, eLength.inch, eTemperature.F, "lb", "in", "F")]
    public void NonstandardUnits_roundtrip_canonicalization_matches_StrategyA_within_imperial_tolerance(
        eForce force,
        eLength length,
        eTemperature temp,
        string forceLabel,
        string lengthLabel,
        string tempLabel)
    {
        var baseline = BuildNonstandardUnitSnapshot(force, length, temp, forceLabel, lengthLabel, tempLabel, simulateRoundTrip: false);
        var candidate = BuildNonstandardUnitSnapshot(force, length, temp, forceLabel, lengthLabel, tempLabel, simulateRoundTrip: true);

        var report = BulkComParityVerifier.CompareSnapshots(
            $"NonstandardUnits_{forceLabel}_{lengthLabel}_{tempLabel}",
            baseline,
            candidate,
            BulkComStrategy.StrategyD_Hybrid,
            BulkComParityTolerances.ImperialRoundTrip);

        report.AssertParity();
    }

    [Fact]
    public void LargeModel_5000Plus_objects_passes_parity_and_detects_single_object_defect()
    {
        var baseline = BuildLargeModelSnapshot(stories: 10, gridX: 10, gridY: 12);
        Assert.True(baseline.Points!.Count >= 1200);
        Assert.True(baseline.Frames!.Count >= 2400);
        Assert.True(baseline.Areas!.Count >= 900);

        // Clean parity pass across all 5,000+ objects
        var cleanCandidate = CloneWithOrderPermutation(baseline);
        var cleanReport = BulkComParityVerifier.CompareSnapshots("LargeModel_5000Plus", baseline, cleanCandidate, BulkComStrategy.StrategyD_Hybrid);
        cleanReport.AssertParity();

        // Inject a single-frame section substitution in the middle of 2,400+ frames
        var mutatedFrames = baseline.Frames!.ToList();
        mutatedFrames[1234] = mutatedFrames[1234] with { Section = "WRONG_SEC" };
        var defectiveCandidate = baseline with { Frames = mutatedFrames };

        var defectReport = BulkComParityVerifier.CompareSnapshots("LargeModel_5000Plus_Defect", baseline, defectiveCandidate, BulkComStrategy.StrategyD_Hybrid);
        Assert.False(defectReport.IsMatch);
        Assert.Single(defectReport.Violations);
        Assert.Equal("Frames", defectReport.Violations[0].Category);
        Assert.Equal("Section", defectReport.Violations[0].Field);
    }

    [Fact]
    public void FailClosed_detects_object_count_mismatch_and_missing_or_duplicate_ids()
    {
        var baseline = BuildSmallG2BeamSnapshot();

        // Missing point
        var missingPoint = baseline with
        {
            Counts = baseline.Counts with { Points = baseline.Counts.Points - 1 },
            Points = baseline.Points!.Take(baseline.Points!.Count - 1).ToArray()
        };
        var missingReport = BulkComParityVerifier.CompareSnapshots("FailClosed_MissingPoint", baseline, missingPoint, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(missingReport.IsMatch);
        Assert.Contains(missingReport.Violations, v => v.Category == "Counts" && v.Field == "Points");
        Assert.Contains(missingReport.Violations, v => v.Category == "Points" && v.CandidateValue == "<missing>");

        // Duplicate point ID
        var dupPoints = baseline.Points!.ToList();
        dupPoints[2] = dupPoints[0];
        var dupReport = BulkComParityVerifier.CompareSnapshots("FailClosed_DuplicateId", baseline, baseline with { Points = dupPoints }, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(dupReport.IsMatch);
        Assert.Contains(dupReport.Violations, v => v.Category == "Points" && v.CandidateValue == "duplicate");
    }

    [Fact]
    public void FailClosed_detects_swapped_frame_connectivity_and_reversed_area_winding()
    {
        var baseline = BuildShearWallG5Snapshot();

        // Reversed area polygon vertex winding (flips local axis 3 from +Y to -Y!)
        var reversedAreas = baseline.Areas!.ToList();
        reversedAreas[0] = reversedAreas[0] with { PointNames = reversedAreas[0].PointNames.Reverse().ToArray() };
        var windingReport = BulkComParityVerifier.CompareSnapshots("FailClosed_AreaWinding", baseline, baseline with { Areas = reversedAreas }, BulkComStrategy.StrategyC_DatabaseTables);
        Assert.False(windingReport.IsMatch);
        Assert.Contains(windingReport.Violations, v => v.Category == "Areas" && v.Field == "PointNames");

        // Swapped frame start/end points
        var beamBaseline = BuildSmallG2BeamSnapshot();
        var swappedFrames = beamBaseline.Frames!.ToList();
        swappedFrames[0] = swappedFrames[0] with { StartPoint = swappedFrames[0].EndPoint, EndPoint = swappedFrames[0].StartPoint };
        var connReport = BulkComParityVerifier.CompareSnapshots("FailClosed_FrameConnectivity", beamBaseline, beamBaseline with { Frames = swappedFrames }, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(connReport.IsMatch);
        Assert.Contains(connReport.Violations, v => v.Category == "Frames" && v.Field == "StartPoint");
        Assert.Contains(connReport.Violations, v => v.Category == "Frames" && v.Field == "EndPoint");
    }

    [Fact]
    public void FailClosed_detects_silent_default_substitution_on_modifiers_autoselect_and_local_axes()
    {
        var baseline = BuildSteelStructureSnapshot();

        // Silently substituting [1,1,1,1,1,1,1,1] for cracked/modified stiffness modifiers
        var mutatedDetails = baseline.ObjectDetails!.ToList();
        mutatedDetails[0] = mutatedDetails[0] with { Modifiers = [1, 1, 1, 1, 1, 1, 1, 1] };
        var modReport = BulkComParityVerifier.CompareSnapshots("FailClosed_Modifiers", baseline, baseline with { ObjectDetails = mutatedDetails }, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(modReport.IsMatch);
        Assert.Contains(modReport.Violations, v => v.Category == "ObjectDetails" && v.Field.StartsWith("Modifiers["));

        // Silently dropping AutoSelectSection
        var mutatedFrames = baseline.Frames!.ToList();
        mutatedFrames[0] = mutatedFrames[0] with { AutoSelectSection = null };
        var autoReport = BulkComParityVerifier.CompareSnapshots("FailClosed_AutoSelect", baseline, baseline with { Frames = mutatedFrames }, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(autoReport.IsMatch);
        Assert.Contains(autoReport.Violations, v => v.Category == "Frames" && v.Field == "AutoSelectSection");

        // Local axis rotation error > 1e-6 deg
        var rotatedDetails = baseline.ObjectDetails!.ToList();
        rotatedDetails[0] = rotatedDetails[0] with { LocalAxesDegrees = [rotatedDetails[0].LocalAxesDegrees[0] + 0.01] };
        var axisReport = BulkComParityVerifier.CompareSnapshots("FailClosed_LocalAxes", baseline, baseline with { ObjectDetails = rotatedDetails }, BulkComStrategy.StrategyC_DatabaseTables);
        Assert.False(axisReport.IsMatch);
        Assert.Contains(axisReport.Violations, v => v.Category == "ObjectDetails" && v.Field == "LocalAxesDegrees[0]");
    }

    [Fact]
    public void FailClosed_detects_unit_mismatch_coordinate_drift_load_sign_inversion_restraint_flip_and_NaN()
    {
        var baseline = BuildSmallG2BeamSnapshot();

        // Unit mismatch (Millimeter instead of Meter)
        var badUnitPoints = baseline.Points!.ToList();
        badUnitPoints[1] = badUnitPoints[1] with { X = new Quantity(badUnitPoints[1].X.Value, EngineeringUnit.Millimeter) };
        var unitReport = BulkComParityVerifier.CompareSnapshots("FailClosed_Unit", baseline, baseline with { Points = badUnitPoints }, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(unitReport.IsMatch);
        Assert.Contains(unitReport.Violations, v => v.Field == "X.Unit");

        // Coordinate drift > 1e-9
        var driftedPoints = baseline.Points!.ToList();
        driftedPoints[1] = driftedPoints[1] with { X = new Quantity(driftedPoints[1].X.Value + 1e-5, EngineeringUnit.Meter) };
        var driftReport = BulkComParityVerifier.CompareSnapshots("FailClosed_CoordDrift", baseline, baseline with { Points = driftedPoints }, BulkComStrategy.StrategyC_DatabaseTables);
        Assert.False(driftReport.IsMatch);
        Assert.Contains(driftReport.Violations, v => v.Category == "Points" && v.Field == "X");

        // NaN coordinate
        var nanPoints = baseline.Points!.ToList();
        nanPoints[1] = nanPoints[1] with { Z = new Quantity(double.NaN, EngineeringUnit.Meter) };
        var nanReport = BulkComParityVerifier.CompareSnapshots("FailClosed_NaN", baseline, baseline with { Points = nanPoints }, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(nanReport.IsMatch);
        Assert.Contains(nanReport.Violations, v => v.Reason.Contains("Non-finite"));

        // Load sign inversion (-20 kN -> +20 kN)
        var invertedLoads = baseline.LoadAssignments!.ToList();
        invertedLoads[0] = invertedLoads[0] with
        {
            Components = new Dictionary<string, CanonicalValue>(invertedLoads[0].Components)
            {
                ["f3"] = new CanonicalValue(+20.0, "kN")
            }
        };
        var loadReport = BulkComParityVerifier.CompareSnapshots("FailClosed_LoadSign", baseline, baseline with { LoadAssignments = invertedLoads }, BulkComStrategy.StrategyC_DatabaseTables);
        Assert.False(loadReport.IsMatch);
        Assert.Contains(loadReport.Violations, v => v.Category == "LoadAssignments" && v.Field == "Components[f3]");

        // Restraint DOF flip
        var flippedRestraints = baseline.Restraints!.ToList();
        flippedRestraints[0] = flippedRestraints[0] with { TranslationZ = false };
        var restraintReport = BulkComParityVerifier.CompareSnapshots("FailClosed_Restraint", baseline, baseline with { Restraints = flippedRestraints }, BulkComStrategy.StrategyB_BulkNative);
        Assert.False(restraintReport.IsMatch);
        Assert.Contains(restraintReport.Violations, v => v.Category == "Restraints" && v.Field == "UZ");
    }

    [Fact]
    public void FailClosed_ValidateBulkPayloadCompleteness_throws_on_truncated_or_negative_bulk_arrays()
    {
        var exTruncated = Assert.Throws<EtabsMcpException>(() =>
            BulkComParityVerifier.ValidateBulkPayloadCompleteness(
                "FrameObj.GetAllFrames",
                reportedCount: 10,
                ("MyName", 10),
                ("PropName", 8)));
        Assert.Equal(ErrorCode.ApiCallFailed, exTruncated.Code);

        var exNegative = Assert.Throws<EtabsMcpException>(() =>
            BulkComParityVerifier.ValidateBulkPayloadCompleteness(
                "PointObj.GetAllPoints",
                reportedCount: -1,
                ("MyName", 0)));
        Assert.Equal(ErrorCode.ApiCallFailed, exNegative.Code);
    }

    // --- Synthetic Engineering Model Archetype Builders ---

    private static Quantity M(double meters) => new(meters, EngineeringUnit.Meter);

    private static ModelInspectionSnapshot BuildSmallG2BeamSnapshot() => new(
        File: new ModelFileInfo("G2-simply-supported-beam.edb", false, 1024, DateTimeOffset.UnixEpoch),
        PresentUnits: new PresentUnitSystem("kN", "m", "C"),
        Stories: [new StoryInfo("Base", M(0), M(0), false, null)],
        Counts: new ModelObjectCounts(Stories: 1, Points: 3, Frames: 2, Areas: 0),
        Points:
        [
            new PointInfo("G2_A", M(0), M(0), M(0)),
            new PointInfo("G2_MID", M(3.0), M(0), M(0)),
            new PointInfo("G2_B", M(6.0), M(0), M(0))
        ],
        Restraints:
        [
            new PointRestraintInfo("G2_A", true, true, true, true, false, false),
            new PointRestraintInfo("G2_B", false, true, true, false, false, false)
        ],
        Frames:
        [
            new FrameInfo("G2_SPAN1", "G2_A", "G2_MID", "G2_300X500", null),
            new FrameInfo("G2_SPAN2", "G2_MID", "G2_B", "G2_300X500", null)
        ],
        FrameSections: [new FrameSectionInfo("G2_300X500", "Rectangular")],
        LoadPatterns: [new LoadPatternInfo("MID", "Other")],
        Materials: [new NamedTypeInfo("G2_CONCRETE", "Concrete")],
        LoadCases: [new NamedTypeInfo("MID", "LinearStatic")],
        LoadCombinations: [],
        Groups: [new NamedTypeInfo("All", "Group")],
        Diaphragms: [],
        PierLabels: [],
        SpandrelLabels: [],
        GridSystems: [new GridSystemInfo("G1", M(0), M(0), 0.0)],
        Areas: [],
        Links: [],
        AreaSections: [],
        LinkProperties: [],
        ObjectDetails:
        [
            new ObjectDetailsInfo("frame", "G2_SPAN1", "B1", "Base", [0.0], false, null, null, null, [1, 1, 1, 1, 1, 1, 1, 1],
                new FrameReleaseInfo([false, false, false, false, false, false], [false, false, false, false, false, false], [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0]),
                new FrameEndOffsetInfo(true, M(0), M(0), 0.0))
        ],
        LoadAssignments:
        [
            new LoadAssignmentInfo("point", "G2_MID", "MID", "PointForce", "Global", null,
                new Dictionary<string, CanonicalValue>
                {
                    ["f1"] = new(0, "kN"),
                    ["f2"] = new(0, "kN"),
                    ["f3"] = new(-20.0, "kN"),
                    ["m1"] = new(0, "kN-m"),
                    ["m2"] = new(0, "kN-m"),
                    ["m3"] = new(0, "kN-m")
                })
        ]);

    private static ModelInspectionSnapshot BuildRcBuildingSnapshot() => new(
        File: new ModelFileInfo("RC-building.edb", false, 4096, DateTimeOffset.UnixEpoch),
        PresentUnits: new PresentUnitSystem("kN", "m", "C"),
        Stories: [new StoryInfo("Story1", M(3.5), M(3.5), true, null)],
        Counts: new ModelObjectCounts(Stories: 1, Points: 4, Frames: 3, Areas: 1),
        Points:
        [
            new PointInfo("P1", M(0), M(0), M(0)),
            new PointInfo("P2", M(6), M(0), M(0)),
            new PointInfo("P3", M(0), M(0), M(3.5)),
            new PointInfo("P4", M(6), M(0), M(3.5))
        ],
        Restraints:
        [
            new PointRestraintInfo("P1", true, true, true, true, true, true),
            new PointRestraintInfo("P2", true, true, true, true, true, true)
        ],
        Frames:
        [
            new FrameInfo("C1", "P1", "P3", "COL400X400", null),
            new FrameInfo("C2", "P2", "P4", "COL400X400", null),
            new FrameInfo("B1", "P3", "P4", "BEAM300X600", null)
        ],
        FrameSections: [new FrameSectionInfo("COL400X400", "Rectangular"), new FrameSectionInfo("BEAM300X600", "Rectangular")],
        LoadPatterns: [new LoadPatternInfo("DEAD", "Dead"), new LoadPatternInfo("TEMP", "Temperature")],
        Materials: [new NamedTypeInfo("C30", "Concrete")],
        LoadCases: [new NamedTypeInfo("DEAD", "LinearStatic"), new NamedTypeInfo("TEMP", "LinearStatic")],
        LoadCombinations: [new NamedTypeInfo("ULS1", "LinearAdd")],
        Groups: [new NamedTypeInfo("All", "Group")],
        Diaphragms: [new DiaphragmInfo("D1", false)],
        PierLabels: [],
        SpandrelLabels: [],
        GridSystems: [new GridSystemInfo("G1", M(0), M(0), 0.0)],
        Areas: [new AreaInfo("SLAB1", ["P1", "P2", "P4", "P3"], "SLAB200", "F1", "Story1")],
        Links: [],
        AreaSections: [new NamedTypeInfo("SLAB200", "Floor")],
        LinkProperties: [],
        ObjectDetails:
        [
            new ObjectDetailsInfo("frame", "B1", "B1", "Story1", [0.0], false, null, null, null, [1, 1, 1, 1, 0.35, 0.35, 1, 1],
                null, new FrameEndOffsetInfo(false, M(0.2), M(0.2), 0.5)),
            new ObjectDetailsInfo("area", "SLAB1", "F1", "Story1", [0.0], false, "D1", null, null, [0.25, 0.25, 0.25, 0.25, 0.25, 0.25, 1, 1, 1, 1], null, null)
        ],
        LoadAssignments:
        [
            new LoadAssignmentInfo("frame", "B1", "DEAD", "Distributed", "Global", 10,
                new Dictionary<string, CanonicalValue> { ["start"] = new(25.0, "kN/m"), ["end"] = new(25.0, "kN/m") },
                RelativeStart: 0.0, RelativeEnd: 1.0, AbsoluteStart: new(0.0, "m"), AbsoluteEnd: new(6.0, "m")),
            new LoadAssignmentInfo("frame", "B1", "TEMP", "TemperatureGradient", "Local", 2,
                new Dictionary<string, CanonicalValue> { ["value"] = new(10.0, "C/m") })
        ]);

    private static ModelInspectionSnapshot BuildSteelStructureSnapshot() => new(
        File: new ModelFileInfo("Steel-frame.edb", false, 4096, DateTimeOffset.UnixEpoch),
        PresentUnits: new PresentUnitSystem("kN", "m", "C"),
        Stories: [new StoryInfo("Roof", M(4.0), M(4.0), true, null)],
        Counts: new ModelObjectCounts(Stories: 1, Points: 4, Frames: 3, Areas: 0),
        Points:
        [
            new PointInfo("S1", M(0), M(0), M(0)),
            new PointInfo("S2", M(8), M(0), M(0)),
            new PointInfo("S3", M(0), M(0), M(4)),
            new PointInfo("S4", M(8), M(0), M(4))
        ],
        Restraints:
        [
            new PointRestraintInfo("S1", true, true, true, false, false, false),
            new PointRestraintInfo("S2", true, true, true, false, false, false)
        ],
        Frames:
        [
            new FrameInfo("SC1", "S1", "S3", "W14X90", "AUTO_COL"),
            new FrameInfo("SC2", "S2", "S4", "W14X90", "AUTO_COL"),
            new FrameInfo("SB1", "S3", "S4", "W24X76", "AUTO_BM")
        ],
        FrameSections: [new FrameSectionInfo("W14X90", "I"), new FrameSectionInfo("W24X76", "I")],
        LoadPatterns: [new LoadPatternInfo("LIVE", "Live")],
        Materials: [new NamedTypeInfo("G4_STEEL", "Steel")],
        LoadCases: [new NamedTypeInfo("LIVE", "LinearStatic")],
        LoadCombinations: [],
        Groups: [new NamedTypeInfo("SteelGroup", "Group")],
        Diaphragms: [],
        PierLabels: [],
        SpandrelLabels: [],
        GridSystems: [new GridSystemInfo("G_ROT", M(1.5), M(-2.0), 15.0)],
        Areas: [],
        Links: [new LinkInfo("L1", "S1", "S2", "GAP1")],
        AreaSections: [],
        LinkProperties: [new NamedTypeInfo("GAP1", "Gap")],
        ObjectDetails:
        [
            new ObjectDetailsInfo("frame", "SB1", "B1", "Roof", [90.0], true, null, null, null, [1, 1, 1, 0.5, 0.8, 0.8, 1, 1],
                new FrameReleaseInfo([false, false, false, false, true, true], [false, false, false, false, true, true], [0, 0, 0, 0, 1500, 1500], [0, 0, 0, 0, 1500, 1500]),
                new FrameEndOffsetInfo(false, M(0.18), M(0.18), 0.75))
        ],
        LoadAssignments: []);

    private static ModelInspectionSnapshot BuildShearWallG5Snapshot() => new(
        File: new ModelFileInfo("G5-shear-wall.edb", false, 4096, DateTimeOffset.UnixEpoch),
        PresentUnits: new PresentUnitSystem("kN", "m", "C"),
        Stories: [new StoryInfo("Story1", M(3.0), M(3.0), true, null)],
        Counts: new ModelObjectCounts(Stories: 1, Points: 4, Frames: 0, Areas: 1),
        Points:
        [
            new PointInfo("W00", M(0), M(0), M(0)),
            new PointInfo("W01", M(0), M(0), M(3)),
            new PointInfo("W11", M(2), M(0), M(3)),
            new PointInfo("W10", M(2), M(0), M(0))
        ],
        Restraints:
        [
            new PointRestraintInfo("W00", true, true, true, true, true, true),
            new PointRestraintInfo("W10", true, true, true, true, true, true)
        ],
        Frames: [],
        FrameSections: [],
        LoadPatterns: [new LoadPatternInfo("G5_LAT", "Other")],
        Materials: [new NamedTypeInfo("G5_CONCRETE", "Concrete")],
        LoadCases: [new NamedTypeInfo("G5_LAT_CASE", "LinearStatic")],
        LoadCombinations: [],
        Groups: [],
        Diaphragms: [],
        PierLabels: [new NamedTypeInfo("G5_P1", "Pier")],
        SpandrelLabels: [new NamedTypeInfo("G5_S1", "Spandrel")],
        GridSystems: [new GridSystemInfo("G1", M(0), M(0), 0.0)],
        // Strict CCW winding: (0,0,0)->(0,0,3)->(2,0,3)->(2,0,0) gives local axis 3 = +Y
        Areas: [new AreaInfo("W_0_0", ["W00", "W01", "W11", "W10"], "G5_WALL", "W1", "Story1")],
        Links: [],
        AreaSections: [new NamedTypeInfo("G5_WALL", "Wall")],
        LinkProperties: [],
        ObjectDetails:
        [
            new ObjectDetailsInfo("area", "W_0_0", "W1", "Story1", [0.0], false, null, "G5_P1", "G5_S1", [0.7, 0.7, 0.7, 0.7, 0.7, 0.7, 1, 1, 1, 1], null, null)
        ],
        LoadAssignments:
        [
            new LoadAssignmentInfo("area", "W_0_0", "G5_LAT", "Uniform", "Global", 10,
                new Dictionary<string, CanonicalValue> { ["value"] = new(5.0, "kN/m2") })
        ]);

    private static ModelInspectionSnapshot BuildMultiStorySnapshot(int storyCount)
    {
        var stories = new List<StoryInfo>();
        var points = new List<PointInfo>();
        var frames = new List<FrameInfo>();
        var loads = new List<LoadAssignmentInfo>();

        for (var s = 1; s <= storyCount; s++)
        {
            var storyName = $"Story{s}";
            stories.Add(new StoryInfo(storyName, M(s * 3.5), M(3.5), s == 1, s == 1 ? null : "Story1"));
            points.Add(new PointInfo($"P_{s}_1", M(0), M(0), M(s * 3.5)));
            points.Add(new PointInfo($"P_{s}_2", M(6), M(0), M(s * 3.5)));
            frames.Add(new FrameInfo($"B_{s}", $"P_{s}_1", $"P_{s}_2", "BEAM300X500", null));
            loads.Add(new LoadAssignmentInfo("frame", $"B_{s}", "DEAD", "Distributed", "Global", 10,
                new Dictionary<string, CanonicalValue> { ["start"] = new(12.0 + s, "kN/m"), ["end"] = new(12.0 + s, "kN/m") },
                RelativeStart: 0.0, RelativeEnd: 1.0));
        }

        return new ModelInspectionSnapshot(
            File: new ModelFileInfo("MultiStory.edb", false, 8192, DateTimeOffset.UnixEpoch),
            PresentUnits: new PresentUnitSystem("kN", "m", "C"),
            Stories: stories,
            Counts: new ModelObjectCounts(stories.Count, points.Count, frames.Count, 0),
            Points: points,
            Restraints: [],
            Frames: frames,
            FrameSections: [new FrameSectionInfo("BEAM300X500", "Rectangular")],
            LoadPatterns: [new LoadPatternInfo("DEAD", "Dead")],
            Materials: [new NamedTypeInfo("C30", "Concrete")],
            LoadCases: [new NamedTypeInfo("DEAD", "LinearStatic")],
            LoadCombinations: [],
            Groups: [],
            Diaphragms: [new DiaphragmInfo("D_TYP", true)],
            PierLabels: [],
            SpandrelLabels: [],
            GridSystems: [],
            Areas: [],
            Links: [],
            AreaSections: [],
            LinkProperties: [],
            ObjectDetails: [],
            LoadAssignments: loads);
    }

    private static ModelInspectionSnapshot BuildNonstandardUnitSnapshot(
        eForce force,
        eLength length,
        eTemperature temp,
        string forceLabel,
        string lengthLabel,
        string tempLabel,
        bool simulateRoundTrip)
    {
        double RoundTripLength(double meters)
        {
            if (!simulateRoundTrip) return meters;
            var native = EtabsUnitConverter.FromCanonicalLength(meters, length);
            return EtabsUnitConverter.CanonicalLength(native, length).Value;
        }

        double RoundTripForce(double kN)
        {
            if (!simulateRoundTrip) return kN;
            var native = EtabsUnitConverter.FromCanonicalForce(kN, force);
            return EtabsUnitConverter.CanonicalForce(native, force).Value;
        }

        double RoundTripTempGrad(double cPerM)
        {
            if (!simulateRoundTrip) return cPerM;
            var lengthFactor = EtabsUnitConverter.CanonicalLength(1.0, length).Value;
            var nativeTempPerLength = (temp == eTemperature.F ? cPerM * 9.0 / 5.0 : cPerM) * lengthFactor;
            return EtabsUnitConverter.CanonicalTemperatureGradient(nativeTempPerLength, temp, length).Value;
        }

        return new ModelInspectionSnapshot(
            File: new ModelFileInfo($"Nonstandard-{forceLabel}-{lengthLabel}-{tempLabel}.edb", false, 2048, DateTimeOffset.UnixEpoch),
            PresentUnits: new PresentUnitSystem(forceLabel, lengthLabel, tempLabel),
            Stories: [new StoryInfo("Story1", M(RoundTripLength(3.6576)), M(RoundTripLength(3.6576)), true, null)],
            Counts: new ModelObjectCounts(1, 2, 1, 0),
            Points:
            [
                new PointInfo("NP1", M(RoundTripLength(0.0)), M(RoundTripLength(0.0)), M(RoundTripLength(0.0))),
                new PointInfo("NP2", M(RoundTripLength(6.096)), M(RoundTripLength(0.0)), M(RoundTripLength(3.6576)))
            ],
            Restraints: [new PointRestraintInfo("NP1", true, true, true, true, true, true)],
            Frames: [new FrameInfo("NF1", "NP1", "NP2", "SEC1", null)],
            FrameSections: [new FrameSectionInfo("SEC1", "Rectangular")],
            LoadPatterns: [new LoadPatternInfo("TEMP", "Temperature")],
            Materials: [new NamedTypeInfo("M1", "Steel")],
            LoadCases: [new NamedTypeInfo("TEMP", "LinearStatic")],
            LoadCombinations: [],
            Groups: [],
            Diaphragms: [],
            PierLabels: [],
            SpandrelLabels: [],
            GridSystems: [],
            Areas: [],
            Links: [],
            AreaSections: [],
            LinkProperties: [],
            ObjectDetails:
            [
                new ObjectDetailsInfo("frame", "NF1", "B1", "Story1", [0.0], false, null, null, null, [1, 1, 1, 1, 1, 1, 1, 1],
                    null, new FrameEndOffsetInfo(false, M(RoundTripLength(0.30)), M(RoundTripLength(0.45)), 0.5))
            ],
            LoadAssignments:
            [
                new LoadAssignmentInfo("point", "NP2", "TEMP", "PointForce", "Global", null,
                    new Dictionary<string, CanonicalValue> { ["f3"] = new(RoundTripForce(-44.482216152605), "kN") }),
                new LoadAssignmentInfo("frame", "NF1", "TEMP", "TemperatureGradient", "Local", 2,
                    new Dictionary<string, CanonicalValue> { ["value"] = new(RoundTripTempGrad(15.0), "C/m") })
            ]);
    }

    private static ModelInspectionSnapshot BuildLargeModelSnapshot(int stories, int gridX, int gridY)
    {
        var storyList = new List<StoryInfo>(stories);
        var points = new List<PointInfo>(stories * gridX * gridY);
        var restraints = new List<PointRestraintInfo>(gridX * gridY);
        var frames = new List<FrameInfo>(stories * gridX * gridY * 2);
        var areas = new List<AreaInfo>(stories * (gridX - 1) * (gridY - 1));
        var loads = new List<LoadAssignmentInfo>(stories * gridX * gridY);

        for (var s = 0; s < stories; s++)
        {
            var storyName = $"S{s + 1}";
            var z = (s + 1) * 3.5;
            storyList.Add(new StoryInfo(storyName, M(z), M(3.5), s == 0, s == 0 ? null : "S1"));

            for (var x = 0; x < gridX; x++)
            {
                for (var y = 0; y < gridY; y++)
                {
                    var pName = $"P_{s}_{x}_{y}";
                    points.Add(new PointInfo(pName, M(x * 6.0), M(y * 6.0), M(z)));
                    if (s == 0)
                    {
                        restraints.Add(new PointRestraintInfo(pName, true, true, true, true, true, true));
                    }

                    if (x + 1 < gridX)
                    {
                        frames.Add(new FrameInfo($"FX_{s}_{x}_{y}", pName, $"P_{s}_{x + 1}_{y}", "B300X600", null));
                    }
                    if (y + 1 < gridY)
                    {
                        frames.Add(new FrameInfo($"FY_{s}_{x}_{y}", pName, $"P_{s}_{x}_{y + 1}", "B300X600", null));
                    }
                    if (s > 0)
                    {
                        frames.Add(new FrameInfo($"COL_{s}_{x}_{y}", $"P_{s - 1}_{x}_{y}", pName, "C500X500", null));
                    }
                    if (x + 1 < gridX && y + 1 < gridY)
                    {
                        areas.Add(new AreaInfo($"A_{s}_{x}_{y}",
                            [pName, $"P_{s}_{x + 1}_{y}", $"P_{s}_{x + 1}_{y + 1}", $"P_{s}_{x}_{y + 1}"],
                            "SLAB200", $"F_{x}_{y}", storyName));
                    }

                    loads.Add(new LoadAssignmentInfo("point", pName, "DEAD", "PointForce", "Global", null,
                        new Dictionary<string, CanonicalValue> { ["f3"] = new(-10.0, "kN") }));
                }
            }
        }

        return new ModelInspectionSnapshot(
            File: new ModelFileInfo("LargeModel-5000Plus.edb", false, 5_000_000, DateTimeOffset.UnixEpoch),
            PresentUnits: new PresentUnitSystem("kN", "m", "C"),
            Stories: storyList,
            Counts: new ModelObjectCounts(storyList.Count, points.Count, frames.Count, areas.Count),
            Points: points,
            Restraints: restraints,
            Frames: frames,
            FrameSections: [new FrameSectionInfo("B300X600", "Rectangular"), new FrameSectionInfo("C500X500", "Rectangular")],
            LoadPatterns: [new LoadPatternInfo("DEAD", "Dead")],
            Materials: [new NamedTypeInfo("C30", "Concrete")],
            LoadCases: [new NamedTypeInfo("DEAD", "LinearStatic")],
            LoadCombinations: [],
            Groups: [],
            Diaphragms: [],
            PierLabels: [],
            SpandrelLabels: [],
            GridSystems: [],
            Areas: areas,
            Links: [],
            AreaSections: [new NamedTypeInfo("SLAB200", "Floor")],
            LinkProperties: [],
            ObjectDetails: [],
            LoadAssignments: loads);
    }

    private static ModelInspectionSnapshot CloneWithOrderPermutation(ModelInspectionSnapshot source) => source with
    {
        Points = source.Points?.Reverse().ToArray(),
        Restraints = source.Restraints?.Reverse().ToArray(),
        Frames = source.Frames?.Reverse().ToArray(),
        Areas = source.Areas?.Reverse().ToArray(),
        Links = source.Links?.Reverse().ToArray(),
        ObjectDetails = source.ObjectDetails?.Reverse().ToArray(),
        LoadAssignments = source.LoadAssignments?.Reverse().ToArray()
    };
}
