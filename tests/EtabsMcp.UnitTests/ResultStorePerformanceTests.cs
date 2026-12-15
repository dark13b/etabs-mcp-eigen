using System.Text.Json;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Pagination;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class ResultStorePerformanceTests
{
    [Fact]
    public async Task One_thousand_frame_force_rows_are_materialized_once_across_all_pages_without_response_shape_growth()
    {
        var rows = Enumerable.Range(0, 1_000).Select(CreateFrameForce).ToArray();
        var gateway = new CountingResultsGateway(rows);
        var store = new InMemoryResultStore();
        var service = new AnalysisResultsService(gateway, FreshSession(), null, store);
        var pages = new List<PageResult<FrameForceResult>>();
        string? cursor = null;

        do
        {
            pages.Add(await service.GetFrameForcesAsync("F1", ["DEAD"], null, cursor, 100));
            cursor = pages[^1].NextCursor;
        }
        while (cursor is not null);

        var repeatedFirstPage = await service.GetFrameForcesAsync("F1", ["DEAD"], null, null, 100);
        var firstPageBytes = JsonSerializer.SerializeToUtf8Bytes(pages[0]).Length;
        var repeatedPageBytes = JsonSerializer.SerializeToUtf8Bytes(repeatedFirstPage).Length;

        Assert.Equal(10, pages.Count);
        Assert.Equal(1_000, pages.Sum(page => page.Items.Count));
        // Originating calls read fresh from ETABS (AUD-17), while identical rows deduplicate in the bounded store.
        Assert.Equal(11, gateway.FrameForceReadCalls);
        Assert.Equal(1, store.Diagnostics.EntryCount);
        Assert.True(store.Diagnostics.BudgetedBytes > 0);
        Assert.Equal(firstPageBytes, repeatedPageBytes);
        Assert.DoesNotContain("resultId", JsonSerializer.Serialize(repeatedFirstPage));
    }

    private static SessionStateMachine FreshSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\performance.edb");
        session.StartAnalysis();
        session.CompleteAnalysis();
        return session;
    }

    private static FrameForceResult CreateFrameForce(int index) => new(
        "F1", new(index * 0.1, "m"), "F1-1", new(index * 0.1, "m"), "DEAD", "Static", index,
        new(1, "kN"), new(2, "kN"), new(3, "kN"), new(4, "kN-m"), new(5, "kN-m"), new(6, "kN-m"));

    private sealed class CountingResultsGateway(IReadOnlyList<FrameForceResult> frameForces) : IEtabsResultsGateway
    {
        public int FrameForceReadCalls { get; private set; }

        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BaseReactionResult>>([]);
        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JointDisplacementResult>>([]);
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JointReactionResult>>([]);

        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            FrameForceReadCalls++;
            return Task.FromResult(frameForces);
        }

        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AreaForceResult>>([]);
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShellStressResult>>([]);
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PierForceResult>>([]);
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SpandrelForceResult>>([]);
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<StoryDriftResult>>([]);
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModalParticipationResult>>([]);
    }
}
