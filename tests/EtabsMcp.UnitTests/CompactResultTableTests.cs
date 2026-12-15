using System.Text.Json;
using EtabsMcp.Application.Results;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;

namespace EtabsMcp.UnitTests;

public sealed class CompactResultTableTests
{
    [Fact]
    public void Every_result_family_round_trips_exact_cells_with_one_deterministic_column_set()
    {
        AssertTable(ResultFamily.BaseReactions,
            new BaseReactionResult("C", "Static", 1, C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m"), C(7, "m"), C(8, "m"), C(9, "m")),
            ["case", "step_type", "step_number", "fx", "fy", "fz", "mx", "my", "mz", "centroid_x", "centroid_y", "centroid_z"],
            ["C", "Static", 1d, 1d, 2d, 3d, 4d, 5d, 6d, 7d, 8d, 9d],
            new Dictionary<string, string> { ["fx"] = "kN", ["fy"] = "kN", ["fz"] = "kN", ["mx"] = "kN-m", ["my"] = "kN-m", ["mz"] = "kN-m", ["centroid_x"] = "m", ["centroid_y"] = "m", ["centroid_z"] = "m" });

        AssertTable(ResultFamily.JointDisplacements,
            new JointDisplacementResult("P1", "E1", "C", "Static", 2, C(1, "m"), C(2, "m"), C(3, "m"), C(4, "rad"), C(5, "rad"), C(6, "rad")),
            ["object_name", "element_name", "case", "step_type", "step_number", "u1", "u2", "u3", "r1", "r2", "r3"],
            ["P1", "E1", "C", "Static", 2d, 1d, 2d, 3d, 4d, 5d, 6d],
            new Dictionary<string, string> { ["u1"] = "m", ["u2"] = "m", ["u3"] = "m", ["r1"] = "rad", ["r2"] = "rad", ["r3"] = "rad" });

        AssertTable(ResultFamily.JointReactions,
            new JointReactionResult("P1", "E1", "C", "Static", 2, C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m")),
            ["object_name", "element_name", "case", "step_type", "step_number", "f1", "f2", "f3", "m1", "m2", "m3"],
            ["P1", "E1", "C", "Static", 2d, 1d, 2d, 3d, 4d, 5d, 6d],
            new Dictionary<string, string> { ["f1"] = "kN", ["f2"] = "kN", ["f3"] = "kN", ["m1"] = "kN-m", ["m2"] = "kN-m", ["m3"] = "kN-m" });

        AssertTable(ResultFamily.FrameForces,
            new FrameForceResult("B1", C(0.25, "m"), "E1", C(0.1, "m"), "COMB1", "Step", 3, C(-120), C(14), C(2), C(1, "kN-m"), C(-3, "kN-m"), C(42, "kN-m")),
            ["object_name", "object_station", "element_name", "element_station", "case", "step_type", "step_number", "p", "v2", "v3", "t", "m2", "m3"],
            ["B1", 0.25d, "E1", 0.1d, "COMB1", "Step", 3d, -120d, 14d, 2d, 1d, -3d, 42d],
            new Dictionary<string, string> { ["object_station"] = "m", ["element_station"] = "m", ["p"] = "kN", ["v2"] = "kN", ["v3"] = "kN", ["t"] = "kN-m", ["m2"] = "kN-m", ["m3"] = "kN-m" });

        AssertTable(ResultFamily.AreaForces,
            new AreaForceResult("A1", "E1", "PE1", "C", "Step", 1, A(1, "kN/m"), A(2, "kN/m"), A(3, "kN/m"), A(4, "kN/m"), A(5, "kN/m"), A(6, "deg"), A(7, "kN/m"), A(8, "kN-m/m"), A(9, "kN-m/m"), A(10, "kN-m/m"), A(11, "kN-m/m"), A(12, "kN-m/m"), A(13, "deg"), A(14, "kN/m"), A(15, "kN/m"), A(16, "kN/m"), A(17, "deg")),
            ["object_name", "element_name", "point_element_name", "case", "step_type", "step_number", "f11", "f22", "f12", "f_max", "f_min", "f_angle", "f_vm", "m11", "m22", "m12", "m_max", "m_min", "m_angle", "v13", "v23", "v_max", "v_angle"],
            ["A1", "E1", "PE1", "C", "Step", 1d, 1d, 2d, 3d, 4d, 5d, 6d, 7d, 8d, 9d, 10d, 11d, 12d, 13d, 14d, 15d, 16d, 17d],
            new Dictionary<string, string> { ["f11"] = "kN/m", ["f22"] = "kN/m", ["f12"] = "kN/m", ["f_max"] = "kN/m", ["f_min"] = "kN/m", ["f_angle"] = "deg", ["f_vm"] = "kN/m", ["m11"] = "kN-m/m", ["m22"] = "kN-m/m", ["m12"] = "kN-m/m", ["m_max"] = "kN-m/m", ["m_min"] = "kN-m/m", ["m_angle"] = "deg", ["v13"] = "kN/m", ["v23"] = "kN/m", ["v_max"] = "kN/m", ["v_angle"] = "deg" });

        AssertTable(ResultFamily.ShellStresses,
            ShellRow(),
            ["object_name", "element_name", "point_element_name", "case", "step_type", "step_number", "s11_top", "s22_top", "s12_top", "s_max_top", "s_min_top", "s_angle_top", "s_vm_top", "s11_bottom", "s22_bottom", "s12_bottom", "s_max_bottom", "s_min_bottom", "s_angle_bottom", "s_vm_bottom", "s13_average", "s23_average", "s_max_average", "s_angle_average"],
            ["A1", "E1", "PE1", "C", "Step", 1d, ..Enumerable.Range(1, 18).Select(value => (object?)(double)value)],
            new Dictionary<string, string> { ["s11_top"] = "kN/m2", ["s22_top"] = "kN/m2", ["s12_top"] = "kN/m2", ["s_max_top"] = "kN/m2", ["s_min_top"] = "kN/m2", ["s_angle_top"] = "deg", ["s_vm_top"] = "kN/m2", ["s11_bottom"] = "kN/m2", ["s22_bottom"] = "kN/m2", ["s12_bottom"] = "kN/m2", ["s_max_bottom"] = "kN/m2", ["s_min_bottom"] = "kN/m2", ["s_angle_bottom"] = "deg", ["s_vm_bottom"] = "kN/m2", ["s13_average"] = "kN/m2", ["s23_average"] = "kN/m2", ["s_max_average"] = "kN/m2", ["s_angle_average"] = "deg" });

        AssertTable(ResultFamily.PierForces, new PierForceResult("L2", "P1", "C", "Top", C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m")),
            ["story", "label", "case", "location", "p", "v2", "v3", "t", "m2", "m3"], ["L2", "P1", "C", "Top", 1d, 2d, 3d, 4d, 5d, 6d],
            new Dictionary<string, string> { ["p"] = "kN", ["v2"] = "kN", ["v3"] = "kN", ["t"] = "kN-m", ["m2"] = "kN-m", ["m3"] = "kN-m" });

        AssertTable(ResultFamily.SpandrelForces, new SpandrelForceResult("L2", "S1", "C", "Bottom", C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m")),
            ["story", "label", "case", "location", "p", "v2", "v3", "t", "m2", "m3"], ["L2", "S1", "C", "Bottom", 1d, 2d, 3d, 4d, 5d, 6d],
            new Dictionary<string, string> { ["p"] = "kN", ["v2"] = "kN", ["v3"] = "kN", ["t"] = "kN-m", ["m2"] = "kN-m", ["m3"] = "kN-m" });

        AssertTable(ResultFamily.StoryDrifts, new StoryDriftResult("L2", "EQX", "Step", 1, "X", -0.004, "P1", C(1, "m"), C(2, "m"), C(3, "m")),
            ["story", "case", "step_type", "step_number", "direction", "drift_ratio", "label", "x", "y", "z"], ["L2", "EQX", "Step", 1d, "X", -0.004d, "P1", 1d, 2d, 3d],
            new Dictionary<string, string> { ["x"] = "m", ["y"] = "m", ["z"] = "m" });

        AssertTable(ResultFamily.ModalParticipation, new ModalParticipationResult("MODAL", "Mode", 1, C(0.8, "s"), .1, .2, .3, .4, .5, .6, .01, .02, .03, .04, .05, .06),
            ["case", "step_type", "mode", "period", "ux", "uy", "uz", "sum_ux", "sum_uy", "sum_uz", "rx", "ry", "rz", "sum_rx", "sum_ry", "sum_rz"],
            ["MODAL", "Mode", 1d, .8d, .1d, .2d, .3d, .4d, .5d, .6d, .01d, .02d, .03d, .04d, .05d, .06d],
            new Dictionary<string, string> { ["period"] = "s" });

        AssertTable(ResultFamily.SteelDesign, new SteelDesignSummary("F1", "Beam", "W14X22", "OK", "C1", C(.5, "ratio"), C(.2, "ratio"), C(.3, "ratio"), C(.4, "ratio"), "C2", C(.1, "ratio"), "C3", C(.2, "ratio"), true),
            ["frame_name", "design_orientation", "design_section", "status", "governing_pmm_combo", "pmm_ratio", "axial_ratio", "major_moment_ratio", "minor_moment_ratio", "governing_major_shear_combo", "major_shear_ratio", "governing_minor_shear_combo", "minor_shear_ratio"],
            ["F1", "Beam", "W14X22", "OK", "C1", .5d, .2d, .3d, .4d, "C2", .1d, "C3", .2d],
            new Dictionary<string, string> { ["pmm_ratio"] = "ratio", ["axial_ratio"] = "ratio", ["major_moment_ratio"] = "ratio", ["minor_moment_ratio"] = "ratio", ["major_shear_ratio"] = "ratio", ["minor_shear_ratio"] = "ratio" });

        AssertTable(ResultFamily.ConcreteBeamDesign, new ConcreteBeamDesignSummary("B1", C(.25, "m"), "T", C(1, "mm2"), C(2, "mm2"), C(3, "mm2"), C(4, "mm2"), "B", C(5, "mm2"), C(6, "mm2"), C(7, "mm2"), C(8, "mm2"), "S", C(9, "mm2"), C(10, "mm2"), C(11, "mm2"), C(12, "mm2"), "TL", C(13, "mm2"), "TT", C(14, "mm2"), "error", "warning", true),
            ["frame_name", "location", "top_combo", "top_area", "top_area_required", "top_area_minimum", "top_area_provided", "bottom_combo", "bottom_area", "bottom_area_required", "bottom_area_minimum", "bottom_area_provided", "major_shear_combo", "major_shear_area", "major_shear_area_required", "major_shear_area_minimum", "major_shear_area_provided", "torsion_longitudinal_combo", "torsion_longitudinal_area", "torsion_total_combo", "torsion_total_area", "error_summary", "warning_summary"],
            ["B1", .25d, "T", 1d, 2d, 3d, 4d, "B", 5d, 6d, 7d, 8d, "S", 9d, 10d, 11d, 12d, "TL", 13d, "TT", 14d, "error", "warning"],
            new Dictionary<string, string> { ["location"] = "m", ["top_area"] = "mm2", ["top_area_required"] = "mm2", ["top_area_minimum"] = "mm2", ["top_area_provided"] = "mm2", ["bottom_area"] = "mm2", ["bottom_area_required"] = "mm2", ["bottom_area_minimum"] = "mm2", ["bottom_area_provided"] = "mm2", ["major_shear_area"] = "mm2", ["major_shear_area_required"] = "mm2", ["major_shear_area_minimum"] = "mm2", ["major_shear_area_provided"] = "mm2", ["torsion_longitudinal_area"] = "mm2", ["torsion_total_area"] = "mm2" });

        AssertTable(ResultFamily.ConcreteColumnDesign, new ConcreteColumnDesignSummary("C1", 1, C(.25, "m"), "P", C(1, "mm2"), C(.4, "ratio"), "MS", C(2, "mm2"), "NS", C(3, "mm2"), "error", "warning", true),
            ["frame_name", "design_option", "location", "governing_pmm_combo", "pmm_area", "pmm_ratio", "governing_major_shear_combo", "major_shear_area", "governing_minor_shear_combo", "minor_shear_area", "error_summary", "warning_summary"],
            ["C1", 1, .25d, "P", 1d, .4d, "MS", 2d, "NS", 3d, "error", "warning"],
            new Dictionary<string, string> { ["location"] = "m", ["pmm_area"] = "mm2", ["pmm_ratio"] = "ratio", ["major_shear_area"] = "mm2", ["minor_shear_area"] = "mm2" });
    }

    [Fact]
    public void Null_cells_are_explicit_and_do_not_shift_following_columns()
    {
        var row = new FrameForceResult("B1", C(1, "m"), "E1", C(2, "m"), "C", "Step", 1, null!, C(14), C(2), C(1, "kN-m"), C(3, "kN-m"), C(4, "kN-m"));
        var table = Assert.IsType<CompactResultTable>(new ResultPresentationService().Present(Stored(ResultFamily.FrameForces, [row]), ResultDetail.Compact, null, 25).Table);

        Assert.Null(table.Rows.Single()[7]);
        Assert.Equal(14d, table.Rows.Single()[8]);
        Assert.DoesNotContain("p", table.Units?.Keys ?? []);
    }

    [Fact]
    public void Inconsistent_canonical_units_are_rejected_in_one_compact_column()
    {
        var rows = new[]
        {
            new FrameForceResult("B1", C(1, "m"), "E1", C(2, "m"), "C", "Step", 1, C(1, "kN"), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m")),
            new FrameForceResult("B2", C(1, "m"), "E2", C(2, "m"), "C", "Step", 2, C(1, "N"), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m"))
        };

        var error = Assert.Throws<EtabsMcpException>(() => new ResultPresentationService().Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25));
        Assert.Equal(ErrorCode.InvalidUnits, error.Code);
    }

    [Fact]
    public void Empty_compact_pages_keep_fixed_columns_and_empty_rows()
    {
        var table = Assert.IsType<CompactResultTable>(new ResultPresentationService().Present(
            Stored(ResultFamily.FrameForces, Array.Empty<FrameForceResult>()), ResultDetail.Compact, null, 25).Table);

        Assert.NotEmpty(table.Columns);
        Assert.Empty(table.Rows);
        Assert.Null(table.Units);
    }

    [Fact]
    public void Compact_and_full_keep_separate_presentation_contracts()
    {
        var stored = Stored(ResultFamily.FrameForces, [new FrameForceResult("B1", C(1, "m"), "E1", C(2, "m"), "C", "Step", 1, C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m"))]);
        var service = new ResultPresentationService();

        var compact = service.Present(stored, ResultDetail.Compact, null, 25);
        var full = service.Present(stored, ResultDetail.Full, null, 25);

        Assert.NotNull(compact.Table);
        Assert.Null(compact.Items);
        Assert.Null(full.Table);
        Assert.IsType<FrameForceResult[]>(full.Items);
    }

    [Fact]
    public void Design_compact_warning_is_result_level_only()
    {
        var stored = Stored(ResultFamily.SteelDesign, [new SteelDesignSummary("F1", "Beam", "W", "OK", "C", C(.5, "ratio"), C(.2, "ratio"), C(.3, "ratio"), C(.4, "ratio"), "C", C(.1, "ratio"), "C", C(.2, "ratio"), true)]);
        var response = new ResultPresentationService().Present(stored, ResultDetail.Compact, null, 25);
        var table = Assert.IsType<CompactResultTable>(response.Table);

        Assert.True(response.RequiresEngineerReview);
        Assert.DoesNotContain("requires_engineer_review", table.Columns);
        Assert.DoesNotContain(table.Rows.Single(), cell => cell is bool);
    }

    [Fact]
    public void Serialized_compact_response_uses_table_rows_and_numeric_cells()
    {
        var response = new ResultPresentationService().Present(
            Stored(ResultFamily.FrameForces, [new FrameForceResult("B1", C(0, "m"), "E1", C(0, "m"), "C", "Step", 1, C(-120), C(14), C(2), C(0, "kN-m"), C(3, "kN-m"), C(42, "kN-m"))]),
            ResultDetail.Compact, null, 25);
        var json = JsonSerializer.SerializeToDocument(response, ToolJson.CreateOptions()).RootElement;

        Assert.True(json.TryGetProperty("table", out var table));
        Assert.False(json.TryGetProperty("items", out _));
        Assert.Equal(JsonValueKind.Array, table.GetProperty("columns").ValueKind);
        Assert.Equal(JsonValueKind.Array, table.GetProperty("rows").ValueKind);
        Assert.Equal(JsonValueKind.Number, table.GetProperty("rows")[0][7].ValueKind);
        Assert.Equal("kN", table.GetProperty("units").GetProperty("p").GetString());
    }

    [Fact]
    public void Compact_cursor_from_one_result_is_rejected_for_another_result()
    {
        var service = new ResultPresentationService();
        var rows = new[] { new FrameForceResult("B1", C(0, "m"), "E1", C(0, "m"), "C", "Step", 1, C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(6, "kN-m")), new FrameForceResult("B2", C(0, "m"), "E2", C(0, "m"), "C", "Step", 2, C(7), C(8), C(9), C(10, "kN-m"), C(11, "kN-m"), C(12, "kN-m")) };
        var first = service.Present(Stored(ResultFamily.FrameForces, rows, "result-a"), ResultDetail.Compact, null, 1);

        var error = Assert.Throws<EtabsMcpException>(() =>
            service.Present(Stored(ResultFamily.FrameForces, rows, "result-b"), ResultDetail.Compact, first.NextCursor, 1));
        Assert.Equal(ErrorCode.InvalidCursor, error.Code);
    }

    private static void AssertTable<T>(ResultFamily family, T row, IReadOnlyList<string> columns, IReadOnlyList<object?> expectedCells, IReadOnlyDictionary<string, string> expectedUnits)
    {
        var response = new ResultPresentationService().Present(Stored(family, [row]), ResultDetail.Compact, null, 25);
        var table = Assert.IsType<CompactResultTable>(response.Table);

        Assert.Equal(columns, table.Columns);
        Assert.Equal(columns.Count, table.Rows.Single().Count);
        Assert.Equal(expectedCells, table.Rows.Single());
        Assert.Equal(expectedUnits, table.Units);
        Assert.Equal(columns.Count, table.Rows.Single().Count);
    }

    private static StoredResult<T> Stored<T>(ResultFamily family, IReadOnlyList<T> rows, string resultId = "res_aaaaaaaaaaaaaaaaaaaaaa") => new(
        resultId, family,
        new("model-1", "r1", family,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? null : 1,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? 1 : null),
        $"query:{family}", rows, rows.Count, 0);

    private static CanonicalValue C(double value, string unit = "kN") => new(value, unit);
    private static CanonicalValue A(double value, string unit) => new(value, unit);

    private static CanonicalValue[] ShellValues() =>
        [C(1, "kN/m2"), C(2, "kN/m2"), C(3, "kN/m2"), C(4, "kN/m2"), C(5, "kN/m2"), C(6, "deg"), C(7, "kN/m2"),
         C(8, "kN/m2"), C(9, "kN/m2"), C(10, "kN/m2"), C(11, "kN/m2"), C(12, "kN/m2"), C(13, "deg"), C(14, "kN/m2"),
         C(15, "kN/m2"), C(16, "kN/m2"), C(17, "kN/m2"), C(18, "deg")];

    private static ShellStressResult ShellRow()
    {
        var values = ShellValues();
        return new("A1", "E1", "PE1", "C", "Step", 1,
            values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7], values[8], values[9],
            values[10], values[11], values[12], values[13], values[14], values[15], values[16], values[17]);
    }
}
