using EtabsMcp.Application.Results;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;

namespace EtabsMcp.UnitTests;

public sealed class ResultQueryTests
{
    [Fact]
    public void Frame_top_max_abs_projects_columns_and_preserves_signed_values()
    {
        var rows = new[] { Frame("F1", -10), Frame("F2", 220), Frame("F3", -250), Frame("F4", 30) };

        var response = new ResultPresentationService().Present(
            Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25,
            ["object_name", "object_station", "case", "m3"],
            rankBy: "m3", rank: ResultRank.MaxAbs, top: 2);

        var table = Assert.IsType<CompactResultTable>(response.Table);
        Assert.Equal(["object_name", "object_station", "case", "m3"], table.Columns);
        Assert.Equal(["object_station", "m3"], table.Units!.Keys);
        Assert.Equal(["m", "kN-m"], table.Units!.Values);
        Assert.Equal(4, response.SourceTotal);
        Assert.Equal(4, response.MatchedTotal);
        Assert.Equal(2, response.Total);
        Assert.Equal("F3", table.Rows[0][0]);
        Assert.Equal(-250d, table.Rows[0][3]);
        Assert.DoesNotContain("p", table.Columns);
        Assert.DoesNotContain("v2", table.Columns);
    }

    [Fact]
    public void Story_direction_filter_is_applied_before_drift_ranking()
    {
        var rows = new[]
        {
            new StoryDriftResult("L2", "EQX", "Step", 1, "X", 0.002, "P1", C(1, "m"), C(2, "m"), C(3, "m")),
            new StoryDriftResult("L3", "EQX", "Step", 2, "Y", -0.9, "P2", C(4, "m"), C(5, "m"), C(6, "m")),
            new StoryDriftResult("L4", "EQX", "Step", 3, "X", -0.01, "P3", C(7, "m"), C(8, "m"), C(9, "m"))
        };

        var response = new ResultPresentationService().Present(
            Stored(ResultFamily.StoryDrifts, rows), ResultDetail.Compact, null, 25,
            ["story", "case", "direction", "drift_ratio"],
            new ResultFilter(Direction: "x"), "drift_ratio", ResultRank.MaxAbs, 5);

        var table = Assert.IsType<CompactResultTable>(response.Table);
        Assert.Equal(2, response.MatchedTotal);
        Assert.Equal(2, response.Total);
        Assert.Equal("L4", table.Rows[0][0]);
        Assert.Equal(-0.01d, table.Rows[0][3]);
    }

    [Fact]
    public void Max_min_and_max_abs_are_distinct_and_nan_is_excluded_only_from_ranking()
    {
        var rows = new[] { Frame("NaN", double.NaN), Frame("Negative", -220), Frame("Positive", 200), Frame("Zero", 0) };
        var service = new ResultPresentationService();

        var max = service.Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25,
            ["object_name", "m3"], rankBy: "m3", rank: ResultRank.Max, top: 1);
        var min = service.Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25,
            ["object_name", "m3"], rankBy: "m3", rank: ResultRank.Min, top: 1);
        var maxAbs = service.Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25,
            ["object_name", "m3"], rankBy: "m3", rank: ResultRank.MaxAbs, top: 1);

        Assert.Equal("Positive", Assert.IsType<CompactResultTable>(max.Table).Rows[0][0]);
        Assert.Equal("Negative", Assert.IsType<CompactResultTable>(min.Table).Rows[0][0]);
        Assert.Equal(-220d, Assert.IsType<CompactResultTable>(maxAbs.Table).Rows[0][1]);
        Assert.Equal(4, max.MatchedTotal);
        Assert.Equal(1, max.Total);

        var natural = service.Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25,
            ["object_name", "m3"]);
        Assert.Equal(double.NaN, Assert.IsType<CompactResultTable>(natural.Table).Rows[0][1]);
    }

    [Fact]
    public void Equal_max_abs_ties_keep_canonical_order()
    {
        var rows = new[] { Frame("First", -220), Frame("Second", 220) };
        var response = new ResultPresentationService().Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25,
            ["object_name", "m3"], rankBy: "m3", rank: ResultRank.MaxAbs, top: 2);

        var table = Assert.IsType<CompactResultTable>(response.Table);
        Assert.Equal("First", table.Rows[0][0]);
        Assert.Equal("Second", table.Rows[1][0]);
    }

    [Fact]
    public void Numeric_station_ranges_and_exact_identifier_matching_are_typed_filters()
    {
        var rows = new[]
        {
            FrameAt("F1", "EQX", 1, 10),
            FrameAt("F2", "EQY", 2, 20),
            FrameAt("F3", "EQX", 3, 30)
        };

        var response = new ResultPresentationService().Present(
            Stored(ResultFamily.FrameForces, rows), ResultDetail.Compact, null, 25,
            ["object_name", "case", "object_station", "m3"],
            new ResultFilter(CaseName: "eqx", ObjectStationMin: 1, ObjectStationMax: 2));

        var table = Assert.IsType<CompactResultTable>(response.Table);
        Assert.Single(table.Rows);
        Assert.Equal("F1", table.Rows[0][0]);
    }

    [Fact]
    public void Filtered_cursor_is_bound_to_filter_projection_rank_and_top()
    {
        var stored = Stored(ResultFamily.FrameForces, Enumerable.Range(0, 4).Select(index => Frame($"F{index}", index)).ToArray());
        var service = new ResultPresentationService();
        var first = service.Present(stored, ResultDetail.Compact, null, 1,
            ["object_name", "m3"], new ResultFilter(CaseName: "EQX"), "m3", ResultRank.Max, 3);

        var second = service.Present(stored, ResultDetail.Compact, first.NextCursor, 1,
            ["object_name", "m3"], new ResultFilter(CaseName: "eqx"), "m3", ResultRank.Max, 3);
        Assert.NotNull(second.Table);

        var wrongFilter = Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, first.NextCursor, 1,
            ["object_name", "m3"], new ResultFilter(CaseName: "OTHER"), "m3", ResultRank.Max, 3));
        Assert.Equal(ErrorCode.InvalidCursor, wrongFilter.Code);

        var wrongProjection = Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, first.NextCursor, 1,
            ["case", "m3"], new ResultFilter(CaseName: "EQX"), "m3", ResultRank.Max, 3));
        Assert.Equal(ErrorCode.InvalidCursor, wrongProjection.Code);

        var wrongRank = Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, first.NextCursor, 1,
            ["object_name", "m3"], new ResultFilter(CaseName: "EQX"), "m3", ResultRank.Min, 3));
        Assert.Equal(ErrorCode.InvalidCursor, wrongRank.Code);

        var wrongTop = Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, first.NextCursor, 1,
            ["object_name", "m3"], new ResultFilter(CaseName: "EQX"), "m3", ResultRank.Max, 2));
        Assert.Equal(ErrorCode.InvalidCursor, wrongTop.Code);
    }

    [Fact]
    public void Invalid_query_shapes_are_rejected_with_bounded_errors()
    {
        var stored = Stored(ResultFamily.FrameForces, new[] { Frame("F1", 1) });
        var service = new ResultPresentationService();

        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Summary, null, 25, ["m3"])).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Full, null, 25, filter: new ResultFilter(Direction: "X"))).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, ["m3", "m3"])).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, [])).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, ["unknown"])).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, rankBy: "object_name", rank: ResultRank.Max, top: 1)).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, rankBy: "m3", rank: (ResultRank)99, top: 1)).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, filter: new ResultFilter(ModeMin: 2))).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, filter: new ResultFilter(ObjectStationMin: 2, ObjectStationMax: 1))).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, top: 1)).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, rankBy: "m3", top: 0)).Code);
        Assert.Equal(ErrorCode.InvalidFilter, Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Compact, null, 25, rankBy: "m3", top: 101)).Code);
    }

    [Fact]
    public void Design_rank_columns_use_the_actual_compact_names()
    {
        var steel = new[] { Steel(0.2), Steel(0.9), Steel(0.4) };
        var steelResponse = new ResultPresentationService().Present(Stored(ResultFamily.SteelDesign, steel), ResultDetail.Compact, null, 25,
            ["frame_name", "status", "pmm_ratio"], rankBy: "pmm_ratio", rank: ResultRank.Max, top: 1);
        Assert.Equal("F0.9", Assert.IsType<CompactResultTable>(steelResponse.Table).Rows[0][0]);

        var beam = new[] { Beam(1), Beam(5), Beam(3) };
        var beamResponse = new ResultPresentationService().Present(Stored(ResultFamily.ConcreteBeamDesign, beam), ResultDetail.Compact, null, 25,
            ["frame_name", "location", "top_area_required"], rankBy: "top_area_required", rank: ResultRank.Max, top: 1);
        Assert.Equal("B5", Assert.IsType<CompactResultTable>(beamResponse.Table).Rows[0][0]);

        var column = new[] { Column(0.1), Column(0.8), Column(0.3) };
        var columnResponse = new ResultPresentationService().Present(Stored(ResultFamily.ConcreteColumnDesign, column), ResultDetail.Compact, null, 25,
            ["frame_name", "location", "governing_pmm_combo", "pmm_ratio"], rankBy: "pmm_ratio", rank: ResultRank.Max, top: 1);
        Assert.Equal("C0.8", Assert.IsType<CompactResultTable>(columnResponse.Table).Rows[0][0]);
    }

    private static FrameForceResult Frame(string name, double m3) => new(
        name, C(0.25, "m"), $"E-{name}", C(0.1, "m"), "EQX", "Step", 1,
        C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(m3, "kN-m"));

    private static FrameForceResult FrameAt(string name, string @case, double station, double m3) => new(
        name, C(station, "m"), $"E-{name}", C(station, "m"), @case, "Step", 1,
        C(1), C(2), C(3), C(4, "kN-m"), C(5, "kN-m"), C(m3, "kN-m"));

    private static SteelDesignSummary Steel(double ratio) => new(
        $"F{ratio}", "Beam", "W", "OK", "C1", C(ratio, "ratio"), C(.2, "ratio"), C(.3, "ratio"), C(.4, "ratio"),
        "C2", C(.1, "ratio"), "C3", C(.2, "ratio"), true);

    private static ConcreteBeamDesignSummary Beam(double area) => new(
        $"B{area}", C(area, "m"), "T", C(1, "mm2"), C(area, "mm2"), C(1, "mm2"), C(2, "mm2"), "B", C(3, "mm2"), C(4, "mm2"), C(5, "mm2"), C(6, "mm2"),
        "S", C(7, "mm2"), C(8, "mm2"), C(9, "mm2"), C(10, "mm2"), "TL", C(11, "mm2"), "TT", C(12, "mm2"), "", "", true);

    private static ConcreteColumnDesignSummary Column(double ratio) => new(
        $"C{ratio}", 1, C(ratio, "m"), "P", C(1, "mm2"), C(ratio, "ratio"), "M", C(2, "mm2"), "N", C(3, "mm2"), "", "", true);

    private static CanonicalValue C(double value, string unit = "kN") => new(value, unit);

    private static StoredResult<T> Stored<T>(ResultFamily family, IReadOnlyList<T> rows) => new(
        "res_aaaaaaaaaaaaaaaaaaaaaa", family,
        new("model-1", "r1", family,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? null : 1,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? 1 : null),
        $"query:{family}", rows, rows.Count, 0);
}
