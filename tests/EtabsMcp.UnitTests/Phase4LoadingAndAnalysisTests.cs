using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Etabs.Units;

namespace EtabsMcp.UnitTests;

public sealed class Phase4LoadingAndAnalysisTests
{
    // =========================================================================
    // Interface & Wiring Contract
    // =========================================================================

    [Fact]
    public void EtabsGateway_implements_IEtabsLoadingAnalysisGateway()
    {
        Assert.True(typeof(IEtabsLoadingAnalysisGateway).IsAssignableFrom(typeof(EtabsGateway)));
    }

    // =========================================================================
    // P0-06: Auto-Seismic ASCE 7-16 & ASCE 7-22
    // =========================================================================

    [Fact]
    public void AutoSeismic_directions_roundtrip_exact_six_element_boolean_array()
    {
        var dirs = new AutoSeismicDirections(
            X: true, XPlusEcc: true, XMinusEcc: false,
            Y: false, YPlusEcc: false, YMinusEcc: true);

        var array = EtabsGateway.ToDirectionArray(dirs);
        Assert.Equal([true, true, false, false, false, true], array);

        var roundTrip = EtabsGateway.MapDirectionsFromArray(array);
        Assert.Equal(dirs, roundTrip);
    }

    [Fact]
    public void AutoSeismic_directions_reject_short_array()
    {
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.MapDirectionsFromArray([true, false]));
        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
    }

    [Fact]
    public void AutoSeismic_Asce716_valid_definition_passes_validation()
    {
        var def = CreateValidAsce716();
        EtabsGateway.ValidateAutoSeismicAsce716(def);
    }

    [Fact]
    public void AutoSeismic_Asce716_rejects_all_false_directions()
    {
        var def = CreateValidAsce716() with
        {
            Directions = new AutoSeismicDirections(false, false, false, false, false, false)
        };
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAutoSeismicAsce716(def));
        Assert.Equal(ErrorCode.InvalidFilter, ex.Code);
    }

    [Fact]
    public void AutoSeismic_Asce716_rejects_invalid_user_z_range_and_user_period()
    {
        var badZ = CreateValidAsce716() with { UserZRange = true, TopZMeters = 3.0, BottomZMeters = 3.0 };
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAutoSeismicAsce716(badZ));

        var badPeriod = CreateValidAsce716() with { PeriodFlag = 3, UserPeriodSeconds = 0.0 };
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAutoSeismicAsce716(badPeriod));

        var badSite = CreateValidAsce716() with { SiteClass = 7 };
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAutoSeismicAsce716(badSite));

        var badR = CreateValidAsce716() with { R = -8.0 };
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAutoSeismicAsce716(badR));
    }

    [Fact]
    public void AutoSeismic_Asce722_table_upsert_and_parse_roundtrip_preserves_other_patterns_and_omits_method_type()
    {
        string[] fields =
        [
            "Name", "IsAuto", "XDir", "XDirPlusE", "XDirMinusE", "YDir", "YDirPlusE", "YDirMinusE",
            "EccRatio", "TopStory", "BotStory", "PeriodType", "CtAndX", "UserT", "MethodType",
            "RSFunc", "Sds", "Sd1", "TL", "SiteClass", "S1", "R", "I", "Omega", "Cd"
        ];

        var existingRows = new List<Dictionary<string, string>>
        {
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Name"] = "EQY22",
                ["IsAuto"] = "No",
                ["YDir"] = "Yes",
                ["EccRatio"] = "0.05",
                ["PeriodType"] = "Program Calculated",
                ["R"] = "6",
                ["I"] = "1.0",
                ["Omega"] = "2.5",
                ["Cd"] = "5.0"
            }
        };

        var def = new AutoSeismicAsce722Definition(
            PatternName: "EQX22",
            Directions: new AutoSeismicDirections(true, true, false, false, false, false),
            EccentricityRatio: 0.05,
            TopStory: "Roof",
            BottomStory: "Base",
            PeriodType: "User Defined",
            UserPeriodSeconds: 1.15,
            Sds: 0.85,
            Sd1: 0.42,
            TlSeconds: 8.0,
            SiteClass: "CD",
            S1: 0.35,
            R: 8.0,
            ImportanceFactor: 1.25,
            Omega0: 3.0,
            Cd: 5.5,
            MethodType: null);

        EtabsGateway.ValidateAutoSeismicAsce722(def);
        var updated = EtabsGateway.UpsertAutoSeismicAsce722Rows(fields, existingRows, def);
        Assert.Equal(2, updated.Count);

        var eqxRow = updated.Single(r => r["Name"] == "EQX22");
        Assert.Equal(string.Empty, eqxRow["MethodType"]);
        Assert.Equal("No", eqxRow["IsAuto"]);

        // Flatten and re-parse through TableRows pipeline
        var flat = EtabsGateway.FlattenTableRows(fields, updated);
        var reparsedRows = EtabsGateway.ParseTableRows(EtabsGateway.Asce722AutoSeismicTableKey, fields, updated.Count, flat);
        var parsed = EtabsGateway.ParseAutoSeismicAsce722Row("EQX22", reparsedRows, "ASCE 7-22");

        Assert.Equal("EQX22", parsed.PatternName);
        Assert.Equal("ASCE 7-22", parsed.CodeName);
        Assert.True(parsed.Directions.X);
        Assert.True(parsed.Directions.XPlusEcc);
        Assert.False(parsed.Directions.XMinusEcc);
        Assert.Equal(0.05, parsed.EccentricityRatio, 6);
        Assert.Equal("Roof", parsed.TopStory);
        Assert.Equal("Base", parsed.BottomStory);
        Assert.Equal("User Defined", parsed.PeriodType);
        Assert.Equal(1.15, parsed.UserPeriodSeconds);
        Assert.Equal(0.85, parsed.Sds);
        Assert.Equal(0.42, parsed.Sd1);
        Assert.Equal(8.0, parsed.TlSeconds);
        Assert.Equal("CD", parsed.SiteClass);
        Assert.Equal(8.0, parsed.R);
        Assert.Equal(1.25, parsed.ImportanceFactor);
        Assert.Equal(3.0, parsed.Omega0);
        Assert.Equal(5.5, parsed.Cd);
    }

    [Fact]
    public void AutoSeismic_Asce722_rejects_invalid_period_type_and_missing_user_period()
    {
        var badPeriodType = new AutoSeismicAsce722Definition(
            "EQX22", new AutoSeismicDirections(true, false, false, false, false, false), 0.05,
            PeriodType: "InvalidMode");
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAutoSeismicAsce722(badPeriodType));

        var missingUserT = new AutoSeismicAsce722Definition(
            "EQX22", new AutoSeismicDirections(true, false, false, false, false, false), 0.05,
            PeriodType: "User Defined", UserPeriodSeconds: null);
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAutoSeismicAsce722(missingUserT));
    }

    // =========================================================================
    // P0-06: Response Spectrum Functions & Load Cases
    // =========================================================================

    [Fact]
    public void User_response_spectrum_table_roundtrip_places_damping_on_first_row_only()
    {
        string[] fields = ["Name", "Period", "Value", "DampRatio", "GUID"];
        var def = new UserResponseSpectrumFunctionDefinition(
            "RS_USER",
            0.05,
            [
                new ResponseSpectrumPoint(0.0, 0.4),
                new ResponseSpectrumPoint(0.2, 1.0),
                new ResponseSpectrumPoint(1.0, 0.5)
            ]);

        EtabsGateway.ValidateUserResponseSpectrumFunction(def);
        var rows = EtabsGateway.UpsertUserResponseSpectrumRows(fields, [], def);
        Assert.Equal(3, rows.Count);
        Assert.Equal("0.05", rows[0]["DampRatio"]);
        Assert.Equal(string.Empty, rows[1]["DampRatio"]);
        Assert.Equal(string.Empty, rows[2]["DampRatio"]);

        var parsed = EtabsGateway.ParseUserResponseSpectrumRows("RS_USER", rows);
        Assert.Equal("RS_USER", parsed.Name);
        Assert.Equal(0.05, parsed.DampingRatio, 6);
        Assert.Equal(3, parsed.Points.Count);
        Assert.Equal(0.2, parsed.Points[1].PeriodSeconds, 6);
        Assert.Equal(1.0, parsed.Points[1].Value, 6);
    }

    [Fact]
    public void User_response_spectrum_rejects_non_increasing_periods_and_invalid_damping()
    {
        var nonIncreasing = new UserResponseSpectrumFunctionDefinition(
            "RS_BAD",
            0.05,
            [new ResponseSpectrumPoint(0.2, 1.0), new ResponseSpectrumPoint(0.2, 0.8)]);
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateUserResponseSpectrumFunction(nonIncreasing));

        var badDamp = new UserResponseSpectrumFunctionDefinition(
            "RS_BAD",
            0.0,
            [new ResponseSpectrumPoint(0.0, 0.4), new ResponseSpectrumPoint(0.5, 1.0)]);
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateUserResponseSpectrumFunction(badDamp));
    }

    [Fact]
    public void Asce716_and_Asce722_response_spectrum_table_roundtrips_succeed()
    {
        string[] fields716 = ["Name", "Ss", "S1", "TL", "SiteClass", "Fa", "Fv", "DampRatio", "GUID"];
        var def716 = new Asce716ResponseSpectrumFunctionDefinition("RS16", 1.2, 0.45, 8.0, "D", 1.02, 1.85, 0.05);
        EtabsGateway.ValidateAsce716ResponseSpectrumFunction(def716);
        var rows716 = EtabsGateway.UpsertAsce716ResponseSpectrumRows(fields716, [], def716);
        var parsed716 = EtabsGateway.ParseAsce716ResponseSpectrumRow("RS16", rows716);
        Assert.Equal(def716, parsed716);

        string[] fields722 = ["Name", "Direction", "Type", "SDS", "SD1", "SMS", "SM1", "TL", "SiteClass", "DampRatio", "GUID"];
        var def722 = new Asce722ResponseSpectrumFunctionDefinition("RS22", 0.9, 0.4, 1.35, 0.6, 8.0, "CD", 0.05, "Horizontal", "Design");
        EtabsGateway.ValidateAsce722ResponseSpectrumFunction(def722);
        var rows722 = EtabsGateway.UpsertAsce722ResponseSpectrumRows(fields722, [], def722);
        var parsed722 = EtabsGateway.ParseAsce722ResponseSpectrumRow("RS22", rows722);
        Assert.Equal(def722, parsed722);
    }

    [Fact]
    public void Asce722_response_spectrum_rejects_missing_spectral_parameters()
    {
        var invalid = new Asce722ResponseSpectrumFunctionDefinition("RS22_EMPTY", null, null, null, null, 8.0, "D");
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateAsce722ResponseSpectrumFunction(invalid));
    }

    [Fact]
    public void Response_spectrum_scale_factor_converts_translational_only_and_preserves_rotational()
    {
        const double gMetersPerSec2 = 9.80665;
        var inFeet = EtabsGateway.FromCanonicalResponseSpectrumScaleFactor("U1", gMetersPerSec2, eLength.ft);
        Assert.Equal(gMetersPerSec2 / 0.3048, inFeet, 6);

        var backToMeters = EtabsGateway.ToCanonicalResponseSpectrumScaleFactor("U1", inFeet, eLength.ft);
        Assert.Equal(gMetersPerSec2, backToMeters, 6);

        var rotInFeet = EtabsGateway.FromCanonicalResponseSpectrumScaleFactor("R3", 1.5, eLength.ft);
        Assert.Equal(1.5, rotInFeet, 10);
    }

    [Fact]
    public void Response_spectrum_load_case_table_upsert_maps_fields_and_validates()
    {
        string[] fields =
        [
            "Name", "LoadName", "Function", "TransAccSF", "RotAccSF", "Angle",
            "ModalCase", "ModalCombo", "RigidResp", "f1", "f2", "td", "DirCombo", "AbsSF", "EccenRatio", "DesignType"
        ];

        var def = new ResponseSpectrumLoadCaseDefinition(
            Name: "RS_XY",
            ModalCase: "Modal",
            Loads:
            [
                new ResponseSpectrumLoadEntry("U1", "RS22", 9.80665, "Global", 0.0),
                new ResponseSpectrumLoadEntry("U2", "RS22", 2.941995, "Global", 0.0)
            ],
            EccentricityRatio: 0.05,
            DampingRatio: 0.05,
            ModalCombination: "CQC",
            DirectionalCombination: "CQC3",
            AbsScaleFactor: 0.3);

        EtabsGateway.ValidateResponseSpectrumLoadCase(def);
        var rows = EtabsGateway.UpsertResponseSpectrumLoadCaseRows(fields, [], def, eLength.m);
        Assert.Equal(2, rows.Count);
        Assert.Equal("U1", rows[0]["LoadName"]);
        Assert.Equal("CQC", rows[0]["ModalCombo"]);
        Assert.Equal("CQC3", rows[0]["DirCombo"]);
        Assert.Equal("0.3", rows[0]["AbsSF"]);
        Assert.Equal("U2", rows[1]["LoadName"]);
    }

    [Fact]
    public void Response_spectrum_load_case_rejects_invalid_direction_and_zero_scale()
    {
        var badDir = new ResponseSpectrumLoadCaseDefinition(
            "RS_BAD", "Modal", [new ResponseSpectrumLoadEntry("U9", "RS22", 9.81)]);
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateResponseSpectrumLoadCase(badDir));

        var zeroScale = new ResponseSpectrumLoadCaseDefinition(
            "RS_BAD", "Modal", [new ResponseSpectrumLoadEntry("U1", "RS22", 0.0)]);
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateResponseSpectrumLoadCase(zeroScale));
    }

    // =========================================================================
    // GAP-05: Multi-Pattern Static Linear & Modal Eigen/Ritz
    // =========================================================================

    [Fact]
    public void Static_linear_multi_pattern_allows_exact_positive_and_negative_scale_factors()
    {
        var def = new StaticLinearLoadCaseDefinition(
            "EQX_TORS",
            [
                new StaticLinearLoadEntry("Load", "TRANS_X", 1.0),
                new StaticLinearLoadEntry("Load", "TORS_X", -0.3)
            ]);

        EtabsGateway.ValidateStaticLinearLoadCase(def);
    }

    [Fact]
    public void Static_linear_rejects_empty_loads_invalid_type_and_non_finite_scale()
    {
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateStaticLinearLoadCase(
            new StaticLinearLoadCaseDefinition("LC1", [])));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateStaticLinearLoadCase(
            new StaticLinearLoadCaseDefinition("LC1", [new StaticLinearLoadEntry("Wind", "W1", 1.0)])));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateStaticLinearLoadCase(
            new StaticLinearLoadCaseDefinition("LC1", [new StaticLinearLoadEntry("Load", "Dead", double.NaN)])));
    }

    [Fact]
    public void Modal_eigen_and_ritz_validation_enforces_mode_bounds_and_parameters()
    {
        EtabsGateway.ValidateModalEigenCase(new ModalEigenCaseDefinition(
            "Modal", MaxModes: 24, MinModes: 12, ShiftFrequency: 0.0, CutoffFrequency: 33.0, ConvergenceTolerance: 1e-9, AllowAutoFrequencyShift: true));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateModalEigenCase(
            new ModalEigenCaseDefinition("Modal", MaxModes: 6, MinModes: 12)));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateModalEigenCase(
            new ModalEigenCaseDefinition("Modal", MaxModes: 12, MinModes: 0)));

        EtabsGateway.ValidateModalRitzCase(new ModalRitzCaseDefinition(
            "ModalRitz", MaxModes: 30, MinModes: 12,
            Loads: [new ModalRitzLoadEntry("Accel", "UX", 5, 99.0)]));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateModalRitzCase(
            new ModalRitzCaseDefinition("ModalRitz", MaxModes: 12, MinModes: 1,
                Loads: [new ModalRitzLoadEntry("Accel", "UX", -1, 99.0)])));
    }

    // =========================================================================
    // GAP-07: Full Load Combination Term Inspection
    // =========================================================================

    [Theory]
    [InlineData(0, "LinearAdd")]
    [InlineData(1, "Envelope")]
    [InlineData(2, "AbsAdd")]
    [InlineData(3, "SRSS")]
    [InlineData(4, "RangeAdd")]
    public void Load_combination_type_codes_map_to_expected_names(int code, string expected)
    {
        Assert.Equal(expected, EtabsGateway.MapLoadingCombinationType(code));
    }

    [Fact]
    public void Load_combination_details_maps_mixed_case_and_combo_terms()
    {
        var details = EtabsGateway.MapLoadCombinationDetails(
            "ENV_STRENGTH",
            1,
            3,
            [eCNameType.LoadCase, eCNameType.LoadCase, eCNameType.LoadCombo],
            ["Dead", "Live", "COMB_SEISMIC"],
            [1.2, 1.6, -1.0]);

        Assert.Equal("ENV_STRENGTH", details.Name);
        Assert.Equal("Envelope", details.CombinationType);
        Assert.Equal(1, details.CombinationTypeCode);
        Assert.Equal(3, details.Terms.Count);
        Assert.Equal(new LoadCombinationTerm("LoadCase", "Dead", 1.2), details.Terms[0]);
        Assert.Equal(new LoadCombinationTerm("LoadCombo", "COMB_SEISMIC", -1.0), details.Terms[2]);
    }

    [Fact]
    public void Load_combination_details_rejects_non_aligned_arrays()
    {
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsGateway.MapLoadCombinationDetails(
            "BAD", 0, 2, [eCNameType.LoadCase], ["Dead"], [1.2]));
        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
    }

    // =========================================================================
    // GAP-20: Frame Distributed Line Loads
    // =========================================================================

    [Theory]
    [InlineData(eForce.kN, eLength.m)]
    [InlineData(eForce.kip, eLength.ft)]
    [InlineData(eForce.N, eLength.mm)]
    [InlineData(eForce.lb, eLength.inch)]
    public void Frame_distributed_force_and_moment_unit_conversions_roundtrip_exactly(eForce force, eLength length)
    {
        const double forcePerMeter = 12.5;
        var presentForce = EtabsGateway.FromCanonicalForcePerLength(forcePerMeter, force, length);
        var backForce = EtabsUnitConverter.CanonicalForcePerLength(presentForce, force, length);
        Assert.Equal(forcePerMeter, backForce.Value, 8);
        Assert.Equal("kN/m", backForce.Unit);

        const double momentPerMeter = 7.25;
        var presentMoment = EtabsGateway.FromCanonicalMomentPerLength(momentPerMeter, force, length);
        var backMoment = EtabsUnitConverter.CanonicalMomentPerLength(presentMoment, force, length);
        Assert.Equal(momentPerMeter, backMoment.Value, 8);
        Assert.Equal("kN-m/m", backMoment.Unit);
    }

    [Fact]
    public void MapFrameDistributedLoads_converts_kip_ft_to_canonical_SI()
    {
        var presentForce = EtabsGateway.FromCanonicalForcePerLength(15.0, eForce.kip, eLength.ft);
        var presentLen = EtabsUnitConverter.FromCanonicalLength(6.0, eLength.ft);

        var items = EtabsGateway.MapFrameDistributedLoads(
            1, eForce.kip, eLength.ft,
            ["B1"], ["Dead"], [1], ["Global"], [10],
            [0.0], [1.0], [0.0], [presentLen], [presentForce], [presentForce]);

        Assert.Single(items);
        Assert.Equal("B1", items[0].FrameName);
        Assert.Equal("ForcePerLength", items[0].LoadTypeName);
        Assert.Equal(6.0, items[0].AbsoluteEndMeters, 6);
        Assert.Equal(15.0, items[0].StartValue, 6);
        Assert.Equal(15.0, items[0].EndValue, 6);
        Assert.Equal("kN/m", items[0].ValueUnit);
    }

    [Fact]
    public void Frame_distributed_load_validation_rejects_bad_type_direction_and_distances()
    {
        var valid = new FrameDistributedLoadAssignment("B1", "Dead", 1, 10, 0.0, 1.0, 12.5, 12.5);
        EtabsGateway.ValidateFrameDistributedLoad(valid);

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateFrameDistributedLoad(valid with { LoadType = 3 }));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateFrameDistributedLoad(valid with { Direction = 12 }));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateFrameDistributedLoad(valid with { StartDistance = 0.8, EndDistance = 0.5 }));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateFrameDistributedLoad(valid with { EndDistance = 1.2, RelativeDistance = true }));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateFrameDistributedLoad(valid with { StartDistance = -0.1, EndDistance = 2.0, RelativeDistance = false }));
    }

    // =========================================================================
    // GAP-22: P-Delta & Static Nonlinear Geometric Nonlinearity
    // =========================================================================

    [Fact]
    public void Global_PDelta_iterative_loads_table_build_and_parse_roundtrip()
    {
        string[] fields = ["AutoMethod", "LoadPattern", "ScaleFactor", "RelConTol"];
        var options = new GlobalPDeltaOptions(
            Method: "Iterative - Based on Loads",
            Loads:
            [
                new PDeltaLoadEntry("Dead", 1.2),
                new PDeltaLoadEntry("Live", 0.5)
            ],
            RelativeConvergenceTolerance: 0.001);

        EtabsGateway.ValidateGlobalPDeltaOptions(options);
        var rows = EtabsGateway.BuildGlobalPDeltaRows(fields, options);
        Assert.Equal(2, rows.Count);

        var flat = EtabsGateway.FlattenTableRows(fields, rows);
        var reparsed = EtabsGateway.ParseTableRows(EtabsGateway.PDeltaOptionTableKey, fields, rows.Count, flat);
        var parsed = EtabsGateway.ParseGlobalPDeltaRows(reparsed);

        Assert.Equal("Iterative - Based on Loads", parsed.Method);
        Assert.Equal(0.001, parsed.RelativeConvergenceTolerance);
        Assert.Equal(2, parsed.Loads.Count);
        Assert.Equal(new PDeltaLoadEntry("Dead", 1.2), parsed.Loads[0]);
        Assert.Equal(new PDeltaLoadEntry("Live", 0.5), parsed.Loads[1]);
    }

    [Fact]
    public void Global_PDelta_validation_rejects_unknown_method_and_empty_iterative_loads()
    {
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGlobalPDeltaOptions(
            new GlobalPDeltaOptions("MagicMethod", [])));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGlobalPDeltaOptions(
            new GlobalPDeltaOptions("Iterative - Based on Loads", [])));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGlobalPDeltaOptions(
            new GlobalPDeltaOptions("Non-Iterative - Based on Mass", [], RelativeConvergenceTolerance: 0.0)));
    }

    [Theory]
    [InlineData(0, "None")]
    [InlineData(1, "PDelta")]
    [InlineData(2, "PDeltaLargeDisplacements")]
    public void StaticNonlinear_geometric_nonlinearity_maps_valid_codes(int code, string expected)
    {
        EtabsGateway.ValidateNonlinearGeometryTypeCode(code);
        Assert.Equal(expected, EtabsGateway.MapNonlinearGeometryTypeName(code));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void StaticNonlinear_geometric_nonlinearity_rejects_invalid_codes(int code)
    {
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateNonlinearGeometryTypeCode(code));
    }

    [Fact]
    public void ApplyEditedTables_validator_throws_on_nonzero_ret_or_fatal_or_errors_and_passes_on_warnings_only()
    {
        // Warnings-only with ret=0 should pass
        EtabsGateway.ValidateApplyEditedTablesResult("TestTable", 0, 0, 0, 2, "Minor warning");

        // Fatal error should throw with log details
        var fatalEx = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateApplyEditedTablesResult("TestTable", 0, 1, 0, 0, "Invalid token in column MethodType"));
        Assert.Equal(ErrorCode.ApiCallFailed, fatalEx.Code);
        Assert.Contains("Invalid token", fatalEx.Message);

        // Non-zero return code should throw
        Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateApplyEditedTablesResult("TestTable", 1, 0, 0, 0, ""));
    }

    private static AutoSeismicAsce716Definition CreateValidAsce716() =>
        new(
            PatternName: "EQX16",
            Directions: new AutoSeismicDirections(true, false, false, false, false, false),
            EccentricityRatio: 0.05,
            PeriodFlag: 2,
            CtType: 0,
            UserPeriodSeconds: 0.0,
            UserZRange: false,
            TopZMeters: 0.0,
            BottomZMeters: 0.0,
            R: 8.0,
            Omega0: 3.0,
            Cd: 5.5,
            ImportanceFactor: 1.0,
            Ss: 1.0,
            S1: 0.4,
            TlSeconds: 8.0,
            SiteClass: 4,
            Fa: 1.1,
            Fv: 1.6);
}
