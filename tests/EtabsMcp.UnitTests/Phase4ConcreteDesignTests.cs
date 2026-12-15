using ETABSv1;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

public sealed class Phase4ConcreteDesignTests
{
    private static readonly string[] MetricBars = ["6", "8", "10", "12", "14", "16", "18", "20", "22", "25", "28", "32"];
    private static readonly string[] ImperialBars = ["#3", "#4", "#5", "#6", "#7", "#8", "#9", "#10", "#11"];

    // =========================================================================
    // P0-07: PropRebar.GetNameList() Resolution & Validation
    // =========================================================================

    [Fact]
    public void ResolveColumnRebarSizes_picks_metric_defaults_when_unspecified()
    {
        var (rebar, tie) = EtabsGateway.ResolveColumnRebarSizes(null, "  ", MetricBars);

        Assert.Equal("16", rebar);
        Assert.Equal("10", tie);
    }

    [Fact]
    public void ResolveColumnRebarSizes_picks_imperial_defaults_when_unspecified()
    {
        var (rebar, tie) = EtabsGateway.ResolveColumnRebarSizes(null, null, ImperialBars);

        Assert.Equal("#5", rebar);
        Assert.Equal("#3", tie);
    }

    [Fact]
    public void ResolveColumnRebarSizes_falls_back_to_first_available_bar_for_custom_catalog()
    {
        var (rebar, tie) = EtabsGateway.ResolveColumnRebarSizes(null, null, ["CUSTOM_A", "CUSTOM_B"]);

        Assert.Equal("CUSTOM_A", rebar);
        Assert.Equal("CUSTOM_A", tie);
    }

    [Fact]
    public void ResolveColumnRebarSizes_accepts_explicit_existing_bar_sizes_case_insensitively()
    {
        var (rebar, tie) = EtabsGateway.ResolveColumnRebarSizes("16m", "10m", ["10M", "16M", "20M"]);

        Assert.Equal("16M", rebar);
        Assert.Equal("10M", tie);
    }

    [Fact]
    public void ResolveColumnRebarSizes_rejects_explicit_nonexistent_rebar_size_without_silent_substitution()
    {
        var ex = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ResolveColumnRebarSizes("#5", "10", MetricBars));

        Assert.Equal(ErrorCode.InvalidIdentifier, ex.Code);
        Assert.Contains("#5", ex.Message);
        Assert.Contains("PropRebar.GetNameList()", ex.Message);
    }

    [Fact]
    public void ResolveColumnRebarSizes_rejects_explicit_nonexistent_tie_size_without_silent_substitution()
    {
        var ex = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ResolveColumnRebarSizes("16", "#3", MetricBars));

        Assert.Equal(ErrorCode.InvalidIdentifier, ex.Code);
        Assert.Contains("#3", ex.Message);
    }

    [Fact]
    public void ResolveColumnRebarSizes_throws_when_model_has_no_rebar_definitions()
    {
        var ex = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ResolveColumnRebarSizes(null, null, []));

        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
    }

    // =========================================================================
    // P0-07: Beam & Column Rebar Input Validation
    // =========================================================================

    [Fact]
    public void ValidateBeamRebarDefinition_accepts_valid_si_definition()
    {
        var def = new ConcreteBeamRebarDefinition("B300x600", "A615Gr60", "A615Gr60", 0.04, 0.04, 0.0012, 0.0012, 0.0008, 0.0008);
        EtabsGateway.ValidateBeamRebarDefinition(def);
    }

    [Fact]
    public void ValidateBeamRebarDefinition_rejects_negative_cover_or_blank_section()
    {
        var negativeCover = new ConcreteBeamRebarDefinition("B300x600", "A615Gr60", "A615Gr60", -0.01, 0.04);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateBeamRebarDefinition(negativeCover)).Code);

        var blankSection = new ConcreteBeamRebarDefinition("  ", "A615Gr60", "A615Gr60", 0.04, 0.04);
        Assert.Equal(ErrorCode.InvalidIdentifier, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateBeamRebarDefinition(blankSection)).Code);
    }

    [Fact]
    public void ValidateColumnRebarDefinition_accepts_valid_rectangular_and_circular_definitions()
    {
        var rect = new ConcreteColumnRebarDefinition("C500x500", "A615Gr60", "A615Gr60", ColumnRebarPattern.Rectangular, ColumnConfinementType.Ties, 0.04, 0, 3, 3);
        var circ = new ConcreteColumnRebarDefinition("C600D", "A615Gr60", "A615Gr60", ColumnRebarPattern.Circular, ColumnConfinementType.Spiral, 0.04, 8, 0, 0);

        EtabsGateway.ValidateColumnRebarDefinition(rect);
        EtabsGateway.ValidateColumnRebarDefinition(circ);
    }

    [Fact]
    public void ValidateColumnRebarDefinition_rejects_invalid_bar_counts_and_non_positive_tie_spacing()
    {
        var badRect = new ConcreteColumnRebarDefinition("C500", "A615Gr60", "A615Gr60", ColumnRebarPattern.Rectangular, ColumnConfinementType.Ties, 0.04, 0, 1, 3);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateColumnRebarDefinition(badRect)).Code);

        var badCirc = new ConcreteColumnRebarDefinition("C600D", "A615Gr60", "A615Gr60", ColumnRebarPattern.Circular, ColumnConfinementType.Spiral, 0.04, 2, 0, 0);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateColumnRebarDefinition(badCirc)).Code);

        var badSpacing = new ConcreteColumnRebarDefinition("C500", "A615Gr60", "A615Gr60", ColumnRebarPattern.Rectangular, ColumnConfinementType.Ties, 0.04, 0, 3, 3, TieSpacingMeters: 0);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateColumnRebarDefinition(badSpacing)).Code);
    }

    // =========================================================================
    // Unit Conversions & Native Classification Mapping
    // =========================================================================

    [Theory]
    [InlineData(0.001, eLength.mm, 1000.0)]
    [InlineData(0.01, eLength.cm, 100.0)]
    [InlineData(1.0, eLength.m, 1.0)]
    [InlineData(0.00064516, eLength.inch, 1.0)]
    public void FromCanonicalArea_converts_square_meters_to_present_area_units(double squareMeters, eLength target, double expected)
    {
        var actual = EtabsGateway.FromCanonicalArea(squareMeters, target);
        Assert.Equal(expected, actual, precision: 6);
    }

    [Fact]
    public void CanonicalInertia_converts_length_fourth_power_to_m4()
    {
        var fromMm4 = EtabsGateway.CanonicalInertia(1_000_000_000_000.0, eLength.mm);
        Assert.Equal("m4", fromMm4.Unit);
        Assert.Equal(1.0, fromMm4.Value, precision: 9);

        var fromCm4 = EtabsGateway.CanonicalInertia(100_000_000.0, eLength.cm);
        Assert.Equal(1.0, fromCm4.Value, precision: 9);
    }

    [Theory]
    [InlineData(0, ConcreteRebarDesignType.None)]
    [InlineData(1, ConcreteRebarDesignType.Column)]
    [InlineData(2, ConcreteRebarDesignType.Beam)]
    [InlineData(99, ConcreteRebarDesignType.None)]
    public void MapConcreteRebarType_maps_etabs_integers_accurately(int raw, ConcreteRebarDesignType expected)
    {
        Assert.Equal(expected, EtabsGateway.MapConcreteRebarType(raw));
    }

    [Theory]
    [InlineData(1, "SteelFrame")]
    [InlineData(2, "ConcreteFrame")]
    [InlineData(3, "CompositeBeam")]
    [InlineData(4, "SteelJoist")]
    [InlineData(7, "NoDesign")]
    [InlineData(13, "CompositeColumn")]
    [InlineData(42, "Unknown(42)")]
    public void MapFrameDesignProcedureName_maps_etabs_procedure_codes(int code, string expected)
    {
        Assert.Equal(expected, EtabsGateway.MapFrameDesignProcedureName(code));
    }

    [Theory]
    [InlineData("ACI 318-19", "ACI318_19")]
    [InlineData("ACI 318-14", "ACI318_14")]
    [InlineData("ACI 318-08/IBC2009", "ACI318_08")]
    [InlineData("Eurocode 2-2004", "EUROCODE_2_2004")]
    [InlineData("AS 3600-2018", "AS_3600_2018")]
    [InlineData("Indian IS 456:2000", "IS_456_2000")]
    public void NormalizeConcreteCodeKey_maps_etabs_code_names_to_oapi_interface_keys(string codeName, string expectedKey)
    {
        Assert.Equal(expectedKey, EtabsGateway.NormalizeConcreteCodeKey(codeName));
    }

    // =========================================================================
    // GAP-11: Frame Section Stiffness Modifiers
    // =========================================================================

    [Fact]
    public void ParseFrameModifiers_maps_all_eight_components_in_oapi_order()
    {
        var modifiers = EtabsGateway.ParseFrameModifiers("B300x600", [1.0, 0.85, 0.85, 0.1, 0.35, 0.35, 1.0, 1.0]);

        Assert.Equal(1.0, modifiers.Area);
        Assert.Equal(0.85, modifiers.ShearArea2);
        Assert.Equal(0.85, modifiers.ShearArea3);
        Assert.Equal(0.1, modifiers.TorsionJ);
        Assert.Equal(0.35, modifiers.Inertia22);
        Assert.Equal(0.35, modifiers.Inertia33);
        Assert.Equal(1.0, modifiers.Mass);
        Assert.Equal(1.0, modifiers.Weight);
    }

    [Fact]
    public void ParseFrameModifiers_rejects_short_or_null_arrays()
    {
        Assert.Equal(ErrorCode.ApiCallFailed, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ParseFrameModifiers("B1", null)).Code);
        Assert.Equal(ErrorCode.ApiCallFailed, Assert.Throws<EtabsMcpException>(() => EtabsGateway.ParseFrameModifiers("B1", [1, 1, 1])).Code);
    }

    // =========================================================================
    // GAP-21: Shear-Wall Unsupported Status & Summary Unit Conversion
    // =========================================================================

    [Fact]
    public async Task RunShearWallDesignAsync_reports_truthful_native_oapi_unsupported_status()
    {
        await using var gateway = new EtabsGateway();
        var status = await gateway.RunShearWallDesignAsync();

        Assert.False(status.IsSupported);
        Assert.Equal(DesignCapabilityStatus.NativeOapiUnsupported, status.StatusCode);
        Assert.Contains("StartDesign", status.Message);
        Assert.False(string.IsNullOrWhiteSpace(status.SuggestedWorkaround));
    }

    [Fact]
    public void MapShearWallPierSummaryRows_converts_present_units_to_canonical_si()
    {
        var rows = EtabsGateway.MapShearWallPierSummaryRows(
            eForce.kN,
            eLength.mm,
            story: ["Story1"],
            pierLabel: ["P1"],
            station: ["Bottom"],
            designType: ["Uniform"],
            pierSecType: ["Uniform Reinforcing"],
            edgeBar: ["16"],
            endBar: ["16"],
            barSpacing: [200.0],
            reinfPercent: [0.0045],
            currPercent: [0.0050],
            dcRatio: [0.72],
            pierLeg: ["Leg 1"],
            asLeft: [1500.0],
            asRight: [1500.0],
            shearAv: [1.2],
            stressCompLeft: [0.012],
            stressCompRight: [0.010],
            stressLimitLeft: [0.025],
            stressLimitRight: [0.025],
            warnMsg: [""],
            errMsg: [""]);

        var row = Assert.Single(rows);
        Assert.Equal("Story1", row.Story);
        Assert.Equal("P1", row.PierLabel);
        Assert.Equal(0.2, row.BarSpacing.Value, precision: 6);
        Assert.Equal("m", row.BarSpacing.Unit);
        Assert.Equal(0.0015, row.AreaSteelLeft.Value, precision: 9);
        Assert.Equal("m2", row.AreaSteelLeft.Unit);
        Assert.Equal(0.0012, row.ShearAreaPerLength.Value, precision: 9);
        Assert.Equal("m2/m", row.ShearAreaPerLength.Unit);
        Assert.Equal(12000.0, row.CompressiveStressLeft.Value, precision: 3);
        Assert.Equal("kN/m2", row.CompressiveStressLeft.Unit);
        Assert.Null(row.WarningMessage);
        Assert.Null(row.ErrorMessage);
    }

    [Fact]
    public void MapShearWallSpandrelSummaryRows_converts_moments_forces_and_areas_to_canonical_si()
    {
        var rows = EtabsGateway.MapShearWallSpandrelSummaryRows(
            eForce.N,
            eLength.mm,
            story: ["Story2"],
            spandrel: ["S1"],
            station: ["Left"],
            topRebar: [2000.0],
            topRebarRatio: [0.008],
            topRebarCombo: ["UDCon1"],
            muTop: [500_000_000.0],
            botRebar: [1800.0],
            botRebarRatio: [0.007],
            botRebarCombo: ["UDCon2"],
            muBot: [450_000_000.0],
            aVert: [0.8],
            aHorz: [0.6],
            shearCombo: ["UDCon1"],
            vu: [250_000.0],
            aDiag: [1200.0],
            shearDiagCombo: ["UDCon1"],
            vuDiag: [220_000.0],
            warnMsg: ["Check detailing"],
            errMsg: [""]);

        var row = Assert.Single(rows);
        Assert.Equal(0.002, row.TopRebarArea.Value, precision: 9);
        Assert.Equal(500.0, row.TopMoment.Value, precision: 6);
        Assert.Equal("kN-m", row.TopMoment.Unit);
        Assert.Equal(250.0, row.ShearForce.Value, precision: 6);
        Assert.Equal("kN", row.ShearForce.Unit);
        Assert.Equal("Check detailing", row.WarningMessage);
        Assert.Null(row.ErrorMessage);
    }

    // =========================================================================
    // GAP-21: Slab Punching Shear Table Parsing & Empty-Table Truthfulness
    // =========================================================================

    [Fact]
    public void ParsePunchingShearTable_returns_empty_unfabricated_report_when_no_rows()
    {
        var report = EtabsGateway.ParsePunchingShearTable([], 0, [], eForce.kN, eLength.m);

        Assert.Equal(EtabsGateway.PunchingShearTableKey, report.TableKey);
        Assert.False(report.HasResults);
        Assert.Empty(report.Results);
        Assert.False(string.IsNullOrWhiteSpace(report.StatusMessage));
    }

    [Fact]
    public void ParsePunchingShearTable_parses_columns_by_field_key_and_converts_units()
    {
        string[] fields =
        [
            "Location", "Story", "Point", "GlobalX", "GlobalY",
            "ReinfType", "Status", "Ratio", "NumRails", "StudPerRail",
            "Combo", "ShrStrMax", "ShrStrCap", "Depth", "Perimeter"
        ];
        string[] data =
        [
            "Interior", "Story1", "12", "6000", "4500",
            "None", "OK", "0.642", "0", "0",
            "UDCon1", "0.0014", "0.0022", "220", "2480",
            "Edge", "Story1", "15", "0", "4500",
            "Studs", "N/C", "N/C", "", "",
            "UDCon2", "", "", "220", "1750"
        ];

        var report = EtabsGateway.ParsePunchingShearTable(fields, 2, data, eForce.kN, eLength.mm);

        Assert.True(report.HasResults);
        Assert.Equal(2, report.Results.Count);

        var first = report.Results[0];
        Assert.Equal("Story1", first.Story);
        Assert.Equal("12", first.PointName);
        Assert.Equal(6.0, first.GlobalX.Value, precision: 6);
        Assert.Equal(4.5, first.GlobalY.Value, precision: 6);
        Assert.Equal(0.642, first.DemandCapacityRatio);
        Assert.Equal("Interior", first.ColumnLocation);
        Assert.Equal(1400.0, first.MaxShearStress!.Value, precision: 3);
        Assert.Equal("kN/m2", first.MaxShearStress.Unit);
        Assert.Equal(0.22, first.EffectiveDepth!.Value, precision: 6);
        Assert.Equal(2.48, first.CriticalPerimeter!.Value, precision: 6);

        var second = report.Results[1];
        Assert.Equal("15", second.PointName);
        Assert.Equal("N/C", second.Status);
        Assert.Null(second.DemandCapacityRatio);
        Assert.Null(second.MaxShearStress);
        Assert.Equal("Edge", second.ColumnLocation);
    }

    [Fact]
    public void ParsePunchingShearTable_throws_on_truncated_table_data()
    {
        var ex = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ParsePunchingShearTable(["Story", "Point", "Ratio"], 2, ["Story1", "12", "0.5"], eForce.kN, eLength.m));

        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
    }

    [Fact]
    public void ParseStrengthCombosFromTable_filters_strength_combos_and_deduplicates()
    {
        string[] fields = ["ComboType", "ComboName"];
        string[] data =
        [
            "Strength", "UDCon1",
            "Service", "Serv1",
            "Strength", "UDCon2",
            "Strength", "UDCon1"
        ];

        var combos = EtabsGateway.ParseStrengthCombosFromTable(fields, 4, data);

        Assert.Equal(["UDCon1", "UDCon2"], combos);
    }
}
