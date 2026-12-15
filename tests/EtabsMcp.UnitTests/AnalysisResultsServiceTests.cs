using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class AnalysisResultsServiceTests
{
    [Fact]
    public void Pier_and_spandrel_result_readers_expose_the_exact_label_selection_and_pagination_contract()
    {
        var expectedParameters = new[] { "labelName", "cases", "combinations", "cursor", "limit", "cancellationToken" };

        foreach (var methodName in new[] { "GetPierForcesAsync", "GetSpandrelForcesAsync" })
        {
            var method = typeof(AnalysisResultsService).GetMethod(methodName);

            Assert.NotNull(method);
            Assert.Equal(expectedParameters, method!.GetParameters().Select(parameter => parameter.Name));
        }
    }

    [Fact]
    public void Area_result_readers_expose_the_same_explicit_selection_and_pagination_contract()
    {
        var expectedParameters = new[] { "areaName", "cases", "combinations", "cursor", "limit", "cancellationToken" };

        foreach (var methodName in new[] { "GetAreaForcesAsync", "GetShellStressesAsync" })
        {
            var method = typeof(AnalysisResultsService).GetMethod(methodName);

            Assert.NotNull(method);
            Assert.Equal(expectedParameters, method!.GetParameters().Select(parameter => parameter.Name));
        }
    }

    [Fact]
    public async Task Stale_results_are_rejected_before_gateway_access()
    {
        var gateway = new FakeResultsGateway();
        var service = new AnalysisResultsService(gateway, OpenSession(fresh: false));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.GetBaseReactionsAsync(["DEAD"], null, null, 100));

        Assert.Equal(ErrorCode.ResultsStale, error.Code);
        Assert.Equal(0, gateway.CallCount);
    }

    [Fact]
    public async Task Explicit_case_selection_is_normalized_and_results_remain_attributed()
    {
        var gateway = new FakeResultsGateway();
        var service = new AnalysisResultsService(gateway, OpenSession(fresh: true));

        var page = await service.GetBaseReactionsAsync([" DEAD ", "DEAD"], ["ENV"], null, 100);

        Assert.Equal(["DEAD"], gateway.Cases);
        Assert.Equal(["ENV"], gateway.Combinations);
        Assert.Equal("DEAD", Assert.Single(page.Items).Case);
        Assert.Equal("kN", page.Items[0].Fx.Unit);
    }

    [Fact]
    public async Task Empty_or_wildcard_selection_is_rejected()
    {
        var service = new AnalysisResultsService(new FakeResultsGateway(), OpenSession(fresh: true));

        var empty = await Assert.ThrowsAsync<EtabsMcpException>(() => service.GetBaseReactionsAsync(null, null, null, 100));
        var wildcard = await Assert.ThrowsAsync<EtabsMcpException>(() => service.GetBaseReactionsAsync(["D*"], null, null, 100));

        Assert.Equal(ErrorCode.InvalidFilter, empty.Code);
        Assert.Equal(ErrorCode.InvalidFilter, wildcard.Code);
    }

    [Fact]
    public async Task Area_force_results_bind_exact_area_selection_and_pagination_to_the_current_revision()
    {
        var gateway = new FakeResultsGateway
        {
            AreaForces =
            [
                new("WALL_A", "WALL_A-1", "WALL_A-1-1", "DEAD", "Static", 0,
                    new(1, "kN/m"), new(2, "kN/m"), new(3, "kN/m"), new(4, "kN/m"), new(5, "kN/m"), new(6, "deg"), new(7, "kN/m"),
                    new(8, "kN-m/m"), new(9, "kN-m/m"), new(10, "kN-m/m"), new(11, "kN-m/m"), new(12, "kN-m/m"), new(13, "deg"),
                    new(14, "kN/m"), new(15, "kN/m"), new(16, "kN/m"), new(17, "deg")),
                new("WALL_A", "WALL_A-1", "WALL_A-1-2", "DEAD", "Static", 0,
                    new(1, "kN/m"), new(2, "kN/m"), new(3, "kN/m"), new(4, "kN/m"), new(5, "kN/m"), new(6, "deg"), new(7, "kN/m"),
                    new(8, "kN-m/m"), new(9, "kN-m/m"), new(10, "kN-m/m"), new(11, "kN-m/m"), new(12, "kN-m/m"), new(13, "deg"),
                    new(14, "kN/m"), new(15, "kN/m"), new(16, "kN/m"), new(17, "deg"))
            ]
        };
        var service = new AnalysisResultsService(gateway, OpenSession(fresh: true));

        var first = await service.GetAreaForcesAsync(" WALL_A ", [" DEAD ", "DEAD"], ["ENV"], null, 1);
        var second = await service.GetAreaForcesAsync("WALL_A", ["DEAD"], ["ENV"], first.NextCursor, 1);

        Assert.Equal("WALL_A", gateway.AreaForceAreaName);
        Assert.Equal(["DEAD"], gateway.Cases);
        Assert.Equal(["ENV"], gateway.Combinations);
        Assert.Equal("kN/m", Assert.Single(first.Items).F11.Unit);
        Assert.Equal("kN-m/m", first.Items[0].M11.Unit);
        Assert.Equal("WALL_A-1-2", Assert.Single(second.Items).PointElementName);
    }

    [Fact]
    public async Task Shell_stress_results_require_a_fresh_model_and_an_exact_area_name()
    {
        var staleGateway = new FakeResultsGateway();
        var staleService = new AnalysisResultsService(staleGateway, OpenSession(fresh: false));
        var freshGateway = new FakeResultsGateway
        {
            ShellStresses =
            [
                new("WALL_A", "WALL_A-1", "WALL_A-1-1", "DEAD", "Static", 0,
                    new(1, "kN/m2"), new(2, "kN/m2"), new(3, "kN/m2"), new(4, "kN/m2"), new(5, "kN/m2"), new(6, "deg"), new(7, "kN/m2"),
                    new(8, "kN/m2"), new(9, "kN/m2"), new(10, "kN/m2"), new(11, "kN/m2"), new(12, "kN/m2"), new(13, "deg"), new(14, "kN/m2"),
                    new(15, "kN/m2"), new(16, "kN/m2"), new(17, "kN/m2"), new(18, "deg"))
            ]
        };
        var freshService = new AnalysisResultsService(freshGateway, OpenSession(fresh: true));

        var stale = await Assert.ThrowsAsync<EtabsMcpException>(() => staleService.GetShellStressesAsync("WALL_A", ["DEAD"], null, null, 100));
        var wildcard = await Assert.ThrowsAsync<EtabsMcpException>(() => freshService.GetShellStressesAsync("WALL_*", ["DEAD"], null, null, 100));
        var page = await freshService.GetShellStressesAsync("WALL_A", [" DEAD "], ["ENV"], null, 100);

        Assert.Equal(ErrorCode.ResultsStale, stale.Code);
        Assert.Equal(0, staleGateway.CallCount);
        Assert.Equal(ErrorCode.InvalidFilter, wildcard.Code);
        Assert.Equal("WALL_A", freshGateway.ShellStressAreaName);
        Assert.Equal(["DEAD"], freshGateway.Cases);
        Assert.Equal(["ENV"], freshGateway.Combinations);
        Assert.Equal("kN/m2", Assert.Single(page.Items).S11Top.Unit);
    }

    [Fact]
    public async Task Pier_force_results_filter_global_output_by_exact_label_and_bind_selection_pagination_to_the_current_revision()
    {
        var gateway = new FakeResultsGateway
        {
            PierForces =
            [
                new("Story 1", "PIER_A", "DEAD", "Bottom", new(1, "kN"), new(2, "kN"), new(3, "kN"), new(4, "kN-m"), new(5, "kN-m"), new(6, "kN-m")),
                new("Story 1", "PIER_OTHER", "DEAD", "Bottom", new(7, "kN"), new(8, "kN"), new(9, "kN"), new(10, "kN-m"), new(11, "kN-m"), new(12, "kN-m")),
                new("Story 2", "PIER_A", "DEAD", "Top", new(13, "kN"), new(14, "kN"), new(15, "kN"), new(16, "kN-m"), new(17, "kN-m"), new(18, "kN-m"))
            ]
        };
        var service = new AnalysisResultsService(gateway, OpenSession(fresh: true));

        var first = await service.GetPierForcesAsync(" PIER_A ", [" DEAD ", "DEAD"], ["ENV"], null, 1);
        var second = await service.GetPierForcesAsync("PIER_A", ["DEAD"], ["ENV"], first.NextCursor, 1);

        Assert.Equal(["DEAD"], gateway.Cases);
        Assert.Equal(["ENV"], gateway.Combinations);
        Assert.Equal("PIER_A", Assert.Single(first.Items).Label);
        Assert.Equal("kN", first.Items[0].P.Unit);
        Assert.Equal("kN-m", first.Items[0].M3.Unit);
        Assert.Equal("Story 2", Assert.Single(second.Items).Story);
    }

    [Fact]
    public async Task Pier_force_results_over_the_native_row_budget_are_rejected_before_paging()
    {
        var gateway = new FakeResultsGateway
        {
            PierForces = Enumerable.Range(0, 10_001)
                .Select(index => new PierForceResult($"Story {index}", "PIER_A", "DEAD", "Bottom",
                    new(1, "kN"), new(2, "kN"), new(3, "kN"), new(4, "kN-m"), new(5, "kN-m"), new(6, "kN-m")))
                .ToArray()
        };
        var service = new AnalysisResultsService(gateway, OpenSession(fresh: true));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.GetPierForcesAsync("PIER_A", ["DEAD"], null, null, 1));

        Assert.Equal(ErrorCode.ResponseTooLarge, error.Code);
    }

    [Fact]
    public async Task Story_drift_results_over_the_native_row_budget_are_rejected_before_paging()
    {
        var gateway = new FakeResultsGateway
        {
            StoryDrifts = Enumerable.Range(0, 10_001)
                .Select(index => new StoryDriftResult($"Story {index}", "DEAD", "Static", 0, "X",
                    0.001, "LABEL", new(0, "m"), new(0, "m"), new(0, "m")))
                .ToArray()
        };
        var service = new AnalysisResultsService(gateway, OpenSession(fresh: true));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.GetStoryDriftsAsync(["DEAD"], null, null, 1));

        Assert.Equal(ErrorCode.ResponseTooLarge, error.Code);
    }

    [Fact]
    public async Task Modal_participation_results_over_the_native_row_budget_are_rejected_before_paging()
    {
        var gateway = new FakeResultsGateway
        {
            ModalParticipations = Enumerable.Range(0, 10_001)
                .Select(index => new ModalParticipationResult("MODAL", "Mode", index, new(1, "s"),
                    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))
                .ToArray()
        };
        var service = new AnalysisResultsService(gateway, OpenSession(fresh: true));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.GetModalParticipationAsync(["MODAL"], null, null, 1));

        Assert.Equal(ErrorCode.ResponseTooLarge, error.Code);
    }

    [Fact]
    public async Task Spandrel_force_results_require_fresh_results_and_filter_global_output_by_exact_label()
    {
        var staleGateway = new FakeResultsGateway();
        var staleService = new AnalysisResultsService(staleGateway, OpenSession(fresh: false));
        var freshGateway = new FakeResultsGateway
        {
            SpandrelForces =
            [
                new("Story 1", "SPAN_A", "DEAD", "Left", new(1, "kN"), new(2, "kN"), new(3, "kN"), new(4, "kN-m"), new(5, "kN-m"), new(6, "kN-m")),
                new("Story 1", "SPAN_OTHER", "DEAD", "Right", new(7, "kN"), new(8, "kN"), new(9, "kN"), new(10, "kN-m"), new(11, "kN-m"), new(12, "kN-m"))
            ]
        };
        var freshService = new AnalysisResultsService(freshGateway, OpenSession(fresh: true));

        var stale = await Assert.ThrowsAsync<EtabsMcpException>(() => staleService.GetSpandrelForcesAsync("SPAN_A", ["DEAD"], null, null, 100));
        var wildcard = await Assert.ThrowsAsync<EtabsMcpException>(() => freshService.GetSpandrelForcesAsync("SPAN_*", ["DEAD"], null, null, 100));
        var page = await freshService.GetSpandrelForcesAsync("SPAN_A", [" DEAD "], ["ENV"], null, 100);

        Assert.Equal(ErrorCode.ResultsStale, stale.Code);
        Assert.Equal(0, staleGateway.CallCount);
        Assert.Equal(ErrorCode.InvalidFilter, wildcard.Code);
        Assert.Equal(["DEAD"], freshGateway.Cases);
        Assert.Equal(["ENV"], freshGateway.Combinations);
        Assert.Equal("SPAN_A", Assert.Single(page.Items).Label);
        Assert.Equal("kN-m", page.Items[0].T.Unit);
    }

    [Fact]
    public async Task Identical_pages_reuse_one_canonical_gateway_read_and_new_analysis_generation_misses()
    {
        var gateway = new FakeResultsGateway
        {
            BaseReactions = [CreateBaseReaction("DEAD"), CreateBaseReaction("DEAD-2")]
        };
        var session = OpenSession(fresh: true, ConnectionOwnership.StartedByServer);
        var store = new EtabsMcp.Application.Results.InMemoryResultStore();
        var service = new AnalysisResultsService(gateway, session, null, store);

        var first = await service.GetBaseReactionsAsync(["DEAD"], null, null, 1);
        var second = await service.GetBaseReactionsAsync(["DEAD"], null, first.NextCursor, 1);

        // Originating result queries always read fresh from ETABS (AUD-17); handle drilldown uses get_result_page.
        Assert.Equal(2, gateway.CallCount);
        Assert.Single(second.Items);
        Assert.Equal(1, store.Diagnostics.EntryCount);

        await service.GetBaseReactionsAsync(["LIVE"], null, null, 1);
        Assert.Equal(3, gateway.CallCount);

        session.StartAnalysis();
        session.CompleteAnalysis();
        await service.GetBaseReactionsAsync(["DEAD"], null, null, 1);
        Assert.Equal(4, gateway.CallCount);
    }

    [Fact]
    public async Task Cached_analysis_data_never_bypasses_results_freshness()
    {
        var gateway = new FakeResultsGateway();
        var session = OpenSession(fresh: true, ConnectionOwnership.StartedByServer);
        var service = new AnalysisResultsService(gateway, session);

        await service.GetBaseReactionsAsync(["DEAD"], null, null, 1);
        session.MarkModelMutated();

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.GetBaseReactionsAsync(["DEAD"], null, null, 1));

        Assert.Equal(ErrorCode.ResultsStale, error.Code);
        Assert.Equal(1, gateway.CallCount);
    }

    private static BaseReactionResult CreateBaseReaction(string name) => new(
        name, "Static", 0, new CanonicalValue(1, "kN"), new(2, "kN"), new(3, "kN"),
        new(4, "kN-m"), new(5, "kN-m"), new(6, "kN-m"), new(0, "m"), new(0, "m"), new(0, "m"));

    private static SessionStateMachine OpenSession(bool fresh, ConnectionOwnership ownership = ConnectionOwnership.Attached)
    {
        var session = new SessionStateMachine();
        session.Connect(ownership);
        session.OpenModel(@"C:\Models\test.edb");
        if (fresh)
        {
            session.StartAnalysis();
            session.CompleteAnalysis();
        }
        return session;
    }

    private sealed class FakeResultsGateway : IEtabsResultsGateway
    {
        public int CallCount { get; private set; }
        public string[] Cases { get; private set; } = [];
        public string[] Combinations { get; private set; } = [];
        public string? AreaForceAreaName { get; private set; }
        public string? ShellStressAreaName { get; private set; }
        public IReadOnlyList<BaseReactionResult> BaseReactions { get; init; } = [BaseReaction("DEAD")];
        public IReadOnlyList<AreaForceResult> AreaForces { get; init; } = [];
        public IReadOnlyList<ShellStressResult> ShellStresses { get; init; } = [];
        public IReadOnlyList<PierForceResult> PierForces { get; init; } = [];
        public IReadOnlyList<SpandrelForceResult> SpandrelForces { get; init; } = [];
        public IReadOnlyList<StoryDriftResult> StoryDrifts { get; init; } = [];
        public IReadOnlyList<ModalParticipationResult> ModalParticipations { get; init; } = [];

        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            CallCount++;
            Cases = cases.ToArray();
            Combinations = combinations.ToArray();
            return Task.FromResult(BaseReactions);
        }

        private static BaseReactionResult BaseReaction(string name) => new(
            name, "Static", 0, new CanonicalValue(1, "kN"), new(2, "kN"), new(3, "kN"),
            new(4, "kN-m"), new(5, "kN-m"), new(6, "kN-m"), new(0, "m"), new(0, "m"), new(0, "m"));

        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JointDisplacementResult>>([]);
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JointReactionResult>>([]);
        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FrameForceResult>>([]);
        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            CallCount++;
            AreaForceAreaName = areaName;
            Cases = cases.ToArray();
            Combinations = combinations.ToArray();
            return Task.FromResult(AreaForces);
        }
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            CallCount++;
            ShellStressAreaName = areaName;
            Cases = cases.ToArray();
            Combinations = combinations.ToArray();
            return Task.FromResult(ShellStresses);
        }
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            CallCount++;
            Cases = cases.ToArray();
            Combinations = combinations.ToArray();
            return Task.FromResult(PierForces);
        }
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            CallCount++;
            Cases = cases.ToArray();
            Combinations = combinations.ToArray();
            return Task.FromResult(SpandrelForces);
        }
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            CallCount++;
            Cases = cases.ToArray();
            Combinations = combinations.ToArray();
            return Task.FromResult(StoryDrifts);
        }
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            CallCount++;
            Cases = cases.ToArray();
            Combinations = combinations.ToArray();
            return Task.FromResult(ModalParticipations);
        }
    }
}
