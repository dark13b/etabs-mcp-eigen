using System.Text.Json;
using EtabsMcp.Application.Results;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;

namespace EtabsMcp.UnitTests;

public sealed class ResultPresentationServiceTests
{
    [Fact]
    public void Frame_summary_selects_maximum_absolute_values_without_losing_the_signed_value()
    {
        var rows = new[]
        {
            Frame(150, -220),
            Frame(-220, 40),
            Frame(180, 180)
        };

        var response = new ResultPresentationService().Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Summary, null, 25);
        var summary = Assert.IsType<ResultSummary>(response.Summary);

        Assert.Equal(-220, summary.Components!["M3"].Value);
        Assert.Equal(220, summary.Components["M3"].AbsoluteValue);
        Assert.Equal(220, summary.Components["P"].AbsoluteValue);
        Assert.Equal(-220, summary.Components["P"].Value);
    }

    [Fact]
    public void Equal_absolute_ties_keep_the_first_canonical_row_deterministically()
    {
        var rows = new[] { Frame(0, -220), Frame(0, 220) };
        var response = new ResultPresentationService().Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Summary, null, 25);
        var summary = Assert.IsType<ResultSummary>(response.Summary);

        Assert.Equal(-220, summary.Components!["M3"].Value);
    }

    [Fact]
    public void Story_drift_summary_preserves_signed_ratio_and_controlling_coordinates()
    {
        var rows = new[]
        {
            new StoryDriftResult("L2", "EQX", "Step", 1, "X", -0.004, "P1", new(1, "m"), new(2, "m"), new(3, "m")),
            new StoryDriftResult("L3", "EQX", "Step", 2, "X", 0.003, "P2", new(4, "m"), new(5, "m"), new(6, "m"))
        };

        var response = new ResultPresentationService().Present(Stored(ResultFamily.StoryDrifts, rows), ResultDetail.Summary, null, 25);
        var governing = Assert.IsType<ResultSummary>(response.Summary).Governing!;

        Assert.Equal(-0.004, governing.Value);
        Assert.Equal(0.004, governing.AbsoluteValue);
        Assert.Equal("L2", governing.Story);
        Assert.Equal(1, governing.X!.Value);
    }

    [Fact]
    public void Modal_summary_reports_modes_period_range_and_cumulative_peaks_without_code_limits()
    {
        var rows = new[]
        {
            new ModalParticipationResult("MODAL", "Mode", 1, new(0.8, "s"), 0, 0, 0, 0.2, 0.3, 0.4, 0, 0, 0, 0.1, 0.2, 0.3),
            new ModalParticipationResult("MODAL", "Mode", 2, new(0.4, "s"), 0, 0, 0, 0.8, 0.7, 0.9, 0, 0, 0, 0.4, 0.5, 0.6)
        };

        var response = new ResultPresentationService().Present(Stored(ResultFamily.ModalParticipation, rows), ResultDetail.Summary, null, 25);
        var modal = Assert.IsType<ResultSummary>(response.Summary).Modal!;

        Assert.Equal(2, modal.ModeCount);
        Assert.Equal(0.4, modal.MinimumPeriod!.Value);
        Assert.Equal(0.8, modal.MaximumPeriod!.Value);
        Assert.Equal(0.8, modal.MaximumSumUx!.Value);
        Assert.Equal(2, modal.MaximumSumUx.Mode);
    }

    [Fact]
    public void Design_compact_pages_hoist_engineer_review_and_remove_the_repeated_row_flag()
    {
        var row = new SteelDesignSummary("F1", "Beam", "W14X22", "OK", "C1", new(0.5, "ratio"),
            new(0.2, "ratio"), new(0.3, "ratio"), new(0.4, "ratio"), "C2", new(0.1, "ratio"), "C3", new(0.2, "ratio"), true);

        var response = new ResultPresentationService().Present(Stored(ResultFamily.SteelDesign, new[] { row }), ResultDetail.Compact, null, 25);
        var json = JsonSerializer.SerializeToDocument(response, ToolJson.CreateOptions()).RootElement;

        Assert.True(json.GetProperty("requires_engineer_review").GetBoolean());
        Assert.Equal("frame_name", json.GetProperty("table").GetProperty("columns")[0].GetString());
        Assert.DoesNotContain("requires_engineer_review", json.GetProperty("table").GetProperty("columns").EnumerateArray()
            .Select(column => column.GetString()));
    }

    [Fact]
    public void Handle_cursors_are_bound_to_result_id_and_detail_mode()
    {
        var rows = Enumerable.Range(0, 101).Select(index => Frame(index, index)).ToArray();
        var service = new ResultPresentationService();
        var stored = Stored(ResultFamily.FrameForces, rows);
        var first = service.Present(stored, ResultDetail.Compact, null, 100);

        Assert.NotNull(first.NextCursor);
        var second = service.Present(stored, ResultDetail.Compact, first.NextCursor, 25);
        var table = Assert.IsType<CompactResultTable>(second.Table);
        Assert.Single(table.Rows);
        Assert.Equal(first.Table!.Columns, table.Columns);

        var wrongDetail = Assert.Throws<EtabsMcpException>(() => service.Present(stored, ResultDetail.Full, first.NextCursor, 25));
        Assert.Equal(ErrorCode.InvalidCursor, wrongDetail.Code);
    }

    [Fact]
    public void Empty_results_return_a_valid_empty_summary()
    {
        var response = new ResultPresentationService().Present(
            Stored(ResultFamily.BaseReactions, Array.Empty<BaseReactionResult>()), ResultDetail.Summary, null, 25);

        Assert.IsType<ResultSummary>(response.Summary);
        Assert.Null(((ResultSummary)response.Summary!).Components);
    }

    [Fact]
    public void Every_result_family_has_a_valid_empty_summary_contract()
    {
        var service = new ResultPresentationService();
        var responses = new ResultResponse[]
        {
            service.Present(Stored(ResultFamily.BaseReactions, Array.Empty<BaseReactionResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.JointDisplacements, Array.Empty<JointDisplacementResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.JointReactions, Array.Empty<JointReactionResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.FrameForces, Array.Empty<FrameForceResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.AreaForces, Array.Empty<AreaForceResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.ShellStresses, Array.Empty<ShellStressResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.PierForces, Array.Empty<PierForceResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.SpandrelForces, Array.Empty<SpandrelForceResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.StoryDrifts, Array.Empty<StoryDriftResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.ModalParticipation, Array.Empty<ModalParticipationResult>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.SteelDesign, Array.Empty<SteelDesignSummary>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.ConcreteBeamDesign, Array.Empty<ConcreteBeamDesignSummary>()), ResultDetail.Summary, null, 25),
            service.Present(Stored(ResultFamily.ConcreteColumnDesign, Array.Empty<ConcreteColumnDesignSummary>()), ResultDetail.Summary, null, 25)
        };

        Assert.Equal(13, responses.Length);
        Assert.All(responses, response =>
        {
            Assert.Equal(0, response.Total);
            Assert.IsType<ResultSummary>(response.Summary);
        });
        Assert.True(responses[^1].RequiresEngineerReview);
    }

    [Fact]
    public void Steel_summary_groups_raw_statuses_and_preserves_the_governing_combination()
    {
        var rows = new[]
        {
            Steel("OK", 0.4, "C1"),
            Steel("NG", -0.9, "C2"),
            Steel("NG", 0.8, "C3")
        };

        var response = new ResultPresentationService().Present(Stored(ResultFamily.SteelDesign, rows), ResultDetail.Summary, null, 25);
        var summary = Assert.IsType<ResultSummary>(response.Summary);

        Assert.Equal(1, summary.StatusCounts!["OK"]);
        Assert.Equal(2, summary.StatusCounts["NG"]);
        Assert.Equal(-0.9, summary.Metrics!["pmm_ratio"].Value);
        Assert.Equal("C2", summary.Metrics["pmm_ratio"].Combination);
        Assert.True(response.RequiresEngineerReview);
    }

    [Fact]
    public void Thousand_frame_summary_stays_within_the_data_payload_budget()
    {
        var rows = Enumerable.Range(0, 1_000).Select(index => Frame(index, -index)).ToArray();
        var response = new ResultPresentationService().Present(Stored(ResultFamily.FrameForces, rows), ResultDetail.Summary, null, 25);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, ToolJson.CreateOptions()).Length;

        Assert.InRange(bytes, 1, 8 * 1024);
    }

    private static FrameForceResult Frame(double p, double m3) => new(
        "F1", new(0, "m"), "E1", new(0, "m"), "EQX", "Static", 0,
        new(p, "kN"), new(1, "kN"), new(2, "kN"), new(3, "kN-m"), new(4, "kN-m"), new(m3, "kN-m"));

    private static SteelDesignSummary Steel(string status, double pmmRatio, string combo) => new(
        "F1", "Beam", "W14X22", status, combo, new(pmmRatio, "ratio"), new(0.2, "ratio"),
        new(0.3, "ratio"), new(0.4, "ratio"), "C2", new(0.1, "ratio"), "C3", new(0.2, "ratio"), true);

    private static StoredResult<T> Stored<T>(ResultFamily family, IReadOnlyList<T> rows) => new(
        "res_aaaaaaaaaaaaaaaaaaaaaa", family,
        new("model-1", "r1", family,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? null : 1,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? 1 : null),
        $"query:{family}", rows, rows.Count, 0);
}
