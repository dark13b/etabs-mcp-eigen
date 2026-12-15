using System.Reflection;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

public sealed class SteelDesignSummaryServiceTests
{
    [Fact]
    public async Task Steel_summary_reads_one_exact_frame_and_marks_each_ratio_as_review_required()
    {
        var gateway = new FakeDesignGateway
        {
            Summaries =
            [
                new("F1", "Column", "W14X90", "OK", "COMBO_1", new(0.82, "ratio"), new(0.43, "ratio"),
                    new(0.75, "ratio"), new(0.52, "ratio"), "COMBO_2", new(0.31, "ratio"), "COMBO_3", new(0.28, "ratio"), false)
            ]
        };
        var service = new DesignResultsService(gateway, OpenModel());

        var summaries = await service.GetSteelSummaryAsync(" F1 ");

        var summary = Assert.Single(summaries);
        Assert.Equal("F1", gateway.FrameName);
        Assert.Equal("W14X90", summary.DesignSection);
        var orientation = typeof(SteelDesignSummary).GetProperty("DesignOrientation");
        Assert.NotNull(orientation);
        Assert.Equal("Column", orientation!.GetValue(summary));
        Assert.Equal("COMBO_1", summary.GoverningPmmCombo);
        Assert.Equal(0.82, summary.PmmRatio.Value);
        Assert.Equal("ratio", summary.PmmRatio.Unit);
        Assert.Equal("COMBO_2", summary.GoverningMajorShearCombo);
        Assert.True(summary.RequiresEngineerReview);
    }

    [Fact]
    public async Task Steel_summary_requires_an_open_model_and_rejects_wildcards_or_a_running_design_before_gateway_access()
    {
        var unopenedGateway = new FakeDesignGateway();
        var unopened = new DesignResultsService(unopenedGateway, ConnectedSession());
        var wildcardGateway = new FakeDesignGateway();
        var wildcard = new DesignResultsService(wildcardGateway, OpenModel());
        var designingGateway = new FakeDesignGateway();
        var designingSession = OpenModel();
        designingSession.StartDesign();
        var designing = new DesignResultsService(designingGateway, designingSession);

        var noModel = await Assert.ThrowsAsync<EtabsMcpException>(() => unopened.GetSteelSummaryAsync("F1"));
        var invalid = await Assert.ThrowsAsync<EtabsMcpException>(() => wildcard.GetSteelSummaryAsync("F*"));
        var inProgress = await Assert.ThrowsAsync<EtabsMcpException>(() => designing.GetSteelSummaryAsync("F1"));

        Assert.Equal(ErrorCode.NoModelOpen, noModel.Code);
        Assert.Equal(ErrorCode.InvalidFilter, invalid.Code);
        Assert.Equal(ErrorCode.OperationInProgress, inProgress.Code);
        Assert.Equal(0, unopenedGateway.ReadCalls);
        Assert.Equal(0, wildcardGateway.ReadCalls);
        Assert.Equal(0, designingGateway.ReadCalls);
    }

    [Fact]
    public async Task Steel_summary_preserves_the_adapter_no_results_contract()
    {
        var gateway = new FakeDesignGateway
        {
            ReadFailure = new EtabsMcpException(ErrorCode.NoResults, "ETABS returned no steel design summary records.")
        };
        var service = new DesignResultsService(gateway, OpenModel());

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.GetSteelSummaryAsync("F1"));

        Assert.Equal(ErrorCode.NoResults, error.Code);
        Assert.Equal(1, gateway.ReadCalls);
    }

    [Fact]
    public async Task Repeated_design_summary_reads_reuse_the_current_design_generation_only()
    {
        var gateway = new FakeDesignGateway
        {
            Summaries =
            [
                new("F1", "Column", "W14X90", "OK", "COMBO_1", new(0.82, "ratio"), new(0.43, "ratio"),
                    new(0.75, "ratio"), new(0.52, "ratio"), "COMBO_2", new(0.31, "ratio"), "COMBO_3", new(0.28, "ratio"), false)
            ]
        };
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\steel.edb");
        var store = new EtabsMcp.Application.Results.InMemoryResultStore();
        var service = new DesignResultsService(gateway, session, store);

        await service.GetSteelSummaryAsync("F1");
        await service.GetSteelSummaryAsync("F1");
        // Originating design queries always read fresh from ETABS even on StartedByServer (AUD-17).
        Assert.Equal(2, gateway.ReadCalls);

        session.StartDesign();
        session.CompleteDesign();
        await service.GetSteelSummaryAsync("F1");
        Assert.Equal(3, gateway.ReadCalls);

        session.MarkModelMutated();
        await service.GetSteelSummaryAsync("F1");
        Assert.Equal(4, gateway.ReadCalls);
    }

    [Theory]
    [InlineData(0, ErrorCode.NoResults)]
    [InlineData(1, ErrorCode.ApiCallFailed)]
    public void Steel_summary_array_validation_maps_empty_or_null_com_arrays_to_existing_error_contracts(int count, ErrorCode expectedCode)
    {
        var method = typeof(EtabsGateway).GetMethod("RequireAlignedResultArrays", BindingFlags.Static | BindingFlags.NonPublic)!;

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, ["DesignSteel.GetSummaryResults_3", count, new Array[] { null! }]));

        var error = Assert.IsType<EtabsMcpException>(exception.InnerException);
        Assert.Equal(expectedCode, error.Code);
    }

    [Fact]
    public void Steel_summary_array_validation_rejects_a_non_null_array_with_the_wrong_length()
    {
        var method = typeof(EtabsGateway).GetMethod("RequireAlignedResultArrays", BindingFlags.Static | BindingFlags.NonPublic)!;

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, ["DesignSteel.GetSummaryResults_3", 2, new Array[] { new string[1] }]));

        var error = Assert.IsType<EtabsMcpException>(exception.InnerException);
        Assert.Equal(ErrorCode.ApiCallFailed, error.Code);
    }

    private static SessionStateMachine ConnectedSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        return session;
    }

    private static SessionStateMachine OpenModel()
    {
        var session = ConnectedSession();
        session.OpenModel(@"C:\Models\steel.edb");
        return session;
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        public int ReadCalls { get; private set; }
        public string? FrameName { get; private set; }
        public Exception? ReadFailure { get; init; }
        public IReadOnlyList<SteelDesignSummary> Summaries { get; init; } = [];

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            FrameName = frameName;
            return ReadFailure is null
                ? Task.FromResult(Summaries)
                : Task.FromException<IReadOnlyList<SteelDesignSummary>>(ReadFailure);
        }

        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);

        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }
}
