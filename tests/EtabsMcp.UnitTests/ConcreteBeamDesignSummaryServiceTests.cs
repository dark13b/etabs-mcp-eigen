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

public sealed class ConcreteBeamDesignSummaryServiceTests
{
    [Fact]
    public async Task Concrete_beam_summary_preserves_governing_design_data_and_requires_engineer_review()
    {
        var gateway = new FakeDesignGateway
        {
            ConcreteBeamSummaries =
            [
                new("B1", new(3, "m"), "TOP_1", new(0.001, "m2"), new(0.002, "m2"), new(0.0008, "m2"), new(0.0022, "m2"),
                    "BOT_1", new(0.0011, "m2"), new(0.0021, "m2"), new(0.0008, "m2"), new(0.0023, "m2"),
                    "V2_1", new(0.0005, "m2"), new(0.0006, "m2"), new(0.0004, "m2"), new(0.0007, "m2"),
                    "TL_1", new(0.0002, "m2"), "TT_1", new(0.0003, "m2"), "ETABS error", "ETABS warning", false)
            ]
        };
        var service = new DesignResultsService(gateway, OpenModel());

        var summaries = await service.GetConcreteBeamSummaryAsync(" B1 ");

        var summary = Assert.Single(summaries);
        Assert.Equal("B1", gateway.FrameName);
        Assert.Equal(3, summary.Location.Value);
        Assert.Equal("m", summary.Location.Unit);
        Assert.Equal("TOP_1", summary.TopCombo);
        Assert.Equal(0.002, summary.TopAreaRequired.Value);
        Assert.Equal("m2", summary.TopAreaRequired.Unit);
        Assert.Equal("V2_1", summary.MajorShearCombo);
        Assert.Equal("TT_1", summary.TorsionTotalCombo);
        Assert.Equal("ETABS error", summary.ErrorSummary);
        Assert.Equal("ETABS warning", summary.WarningSummary);
        Assert.True(summary.RequiresEngineerReview);
    }

    [Fact]
    public async Task Concrete_beam_summary_requires_an_open_model_and_rejects_blank_or_wildcard_names_or_a_running_design_before_gateway_access()
    {
        var unopenedGateway = new FakeDesignGateway();
        var blankGateway = new FakeDesignGateway();
        var wildcardGateway = new FakeDesignGateway();
        var designingGateway = new FakeDesignGateway();
        var designingSession = OpenModel();
        designingSession.StartDesign();

        var noModel = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(unopenedGateway, ConnectedSession()).GetConcreteBeamSummaryAsync("B1"));
        var blank = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(blankGateway, OpenModel()).GetConcreteBeamSummaryAsync("   "));
        var invalid = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(wildcardGateway, OpenModel()).GetConcreteBeamSummaryAsync("B*"));
        var inProgress = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(designingGateway, designingSession).GetConcreteBeamSummaryAsync("B1"));

        Assert.Equal(ErrorCode.NoModelOpen, noModel.Code);
        Assert.Equal(ErrorCode.InvalidFilter, blank.Code);
        Assert.Equal(ErrorCode.InvalidFilter, invalid.Code);
        Assert.Equal(ErrorCode.OperationInProgress, inProgress.Code);
        Assert.Equal(0, unopenedGateway.ConcreteReadCalls);
        Assert.Equal(0, blankGateway.ConcreteReadCalls);
        Assert.Equal(0, wildcardGateway.ConcreteReadCalls);
        Assert.Equal(0, designingGateway.ConcreteReadCalls);
    }

    [Fact]
    public async Task Concrete_beam_summary_preserves_the_adapter_no_results_contract()
    {
        var gateway = new FakeDesignGateway { ConcreteReadFailure = new EtabsMcpException(ErrorCode.NoResults, "ETABS returned no concrete beam design summary records.") };

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(gateway, OpenModel()).GetConcreteBeamSummaryAsync("B1"));

        Assert.Equal(ErrorCode.NoResults, error.Code);
        Assert.Equal(1, gateway.ConcreteReadCalls);
    }

    [Theory]
    [InlineData(0, ErrorCode.NoResults)]
    [InlineData(1, ErrorCode.ApiCallFailed)]
    public void Concrete_beam_summary_array_validation_handles_empty_and_null_com_output(int count, ErrorCode expectedCode)
    {
        var method = typeof(EtabsGateway).GetMethod("RequireAlignedResultArrays", BindingFlags.Static | BindingFlags.NonPublic)!;

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, ["DesignConcrete.GetSummaryResultsBeam_2", count, new Array[] { null! }]));

        Assert.Equal(expectedCode, Assert.IsType<EtabsMcpException>(exception.InnerException).Code);
    }

    [Fact]
    public void Concrete_beam_summary_array_validation_rejects_misaligned_com_output()
    {
        var method = typeof(EtabsGateway).GetMethod("RequireAlignedResultArrays", BindingFlags.Static | BindingFlags.NonPublic)!;

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, ["DesignConcrete.GetSummaryResultsBeam_2", 2, new Array[] { new double[1] }]));

        Assert.Equal(ErrorCode.ApiCallFailed, Assert.IsType<EtabsMcpException>(exception.InnerException).Code);
    }

    [Fact]
    public void Concrete_beam_summary_empty_output_does_not_describe_the_result_as_steel()
    {
        var method = typeof(EtabsGateway).GetMethod("RequireAlignedResultArrays", BindingFlags.Static | BindingFlags.NonPublic)!;

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, ["DesignConcrete.GetSummaryResultsBeam_2", 0, new Array[] { null! }]));

        Assert.Equal("ETABS returned no design summary records for the requested frame.", Assert.IsType<EtabsMcpException>(exception.InnerException).Message);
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
        session.OpenModel(@"C:\Models\concrete.edb");
        return session;
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        public int ConcreteReadCalls { get; private set; }
        public string? FrameName { get; private set; }
        public Exception? ConcreteReadFailure { get; init; }
        public IReadOnlyList<ConcreteBeamDesignSummary> ConcreteBeamSummaries { get; init; } = [];

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);

        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            ConcreteReadCalls++;
            FrameName = frameName;
            return ConcreteReadFailure is null
                ? Task.FromResult(ConcreteBeamSummaries)
                : Task.FromException<IReadOnlyList<ConcreteBeamDesignSummary>>(ConcreteReadFailure);
        }

        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }
}
