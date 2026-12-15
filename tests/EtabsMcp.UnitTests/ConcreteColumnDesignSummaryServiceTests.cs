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

public sealed class ConcreteColumnDesignSummaryServiceTests
{
    [Fact]
    public async Task Concrete_column_summary_preserves_design_option_governing_results_and_requires_engineer_review()
    {
        var gateway = new FakeDesignGateway
        {
            ConcreteColumnSummaries =
            [
                new("C1", 7, new(3, "m"), "PMM_1", new(0.001, "m2"), new(0.82, "ratio"),
                    "VMAJOR_1", new(0.0005, "m2"), "VMINOR_1", new(0.0006, "m2"), "ETABS error", "ETABS warning", false)
            ]
        };
        var service = new DesignResultsService(gateway, OpenModel());

        var summaries = await service.GetConcreteColumnSummaryAsync(" C1 ");

        var summary = Assert.Single(summaries);
        Assert.Equal("C1", gateway.FrameName);
        Assert.Equal(7, summary.DesignOption);
        Assert.Equal(3, summary.Location.Value);
        Assert.Equal("m", summary.Location.Unit);
        Assert.Equal("PMM_1", summary.GoverningPmmCombo);
        Assert.Equal(0.001, summary.PmmArea.Value);
        Assert.Equal("m2", summary.PmmArea.Unit);
        Assert.Equal(0.82, summary.PmmRatio.Value);
        Assert.Equal("ratio", summary.PmmRatio.Unit);
        Assert.Equal("VMAJOR_1", summary.GoverningMajorShearCombo);
        Assert.Equal("VMINOR_1", summary.GoverningMinorShearCombo);
        Assert.Equal("ETABS error", summary.ErrorSummary);
        Assert.Equal("ETABS warning", summary.WarningSummary);
        Assert.True(summary.RequiresEngineerReview);
    }

    [Fact]
    public async Task Concrete_column_summary_requires_an_open_model_and_rejects_blank_or_wildcard_names_or_a_running_design_before_gateway_access()
    {
        var unopenedGateway = new FakeDesignGateway();
        var blankGateway = new FakeDesignGateway();
        var wildcardGateway = new FakeDesignGateway();
        var designingGateway = new FakeDesignGateway();
        var designingSession = OpenModel();
        designingSession.StartDesign();

        var noModel = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(unopenedGateway, ConnectedSession()).GetConcreteColumnSummaryAsync("C1"));
        var blank = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(blankGateway, OpenModel()).GetConcreteColumnSummaryAsync("   "));
        var invalid = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(wildcardGateway, OpenModel()).GetConcreteColumnSummaryAsync("C*"));
        var inProgress = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(designingGateway, designingSession).GetConcreteColumnSummaryAsync("C1"));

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
    public async Task Concrete_column_summary_preserves_the_adapter_no_results_contract()
    {
        var gateway = new FakeDesignGateway { ConcreteReadFailure = new EtabsMcpException(ErrorCode.NoResults, "ETABS returned no concrete column design summary records.") };

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => new DesignResultsService(gateway, OpenModel()).GetConcreteColumnSummaryAsync("C1"));

        Assert.Equal(ErrorCode.NoResults, error.Code);
        Assert.Equal(1, gateway.ConcreteReadCalls);
    }

    [Theory]
    [InlineData(0, ErrorCode.NoResults)]
    [InlineData(1, ErrorCode.ApiCallFailed)]
    public void Concrete_column_summary_array_validation_handles_zero_count_null_and_positive_count_null_com_output(int count, ErrorCode expectedCode)
    {
        var method = typeof(EtabsGateway).GetMethod("RequireAlignedResultArrays", BindingFlags.Static | BindingFlags.NonPublic)!;

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, ["DesignConcrete.GetSummaryResultsColumn", count, new Array[] { null! }]));

        Assert.Equal(expectedCode, Assert.IsType<EtabsMcpException>(exception.InnerException).Code);
    }

    [Fact]
    public void Concrete_column_summary_array_validation_rejects_misaligned_com_output_before_mapping()
    {
        var method = typeof(EtabsGateway).GetMethod("RequireAlignedResultArrays", BindingFlags.Static | BindingFlags.NonPublic)!;

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, ["DesignConcrete.GetSummaryResultsColumn", 2, new Array[] { new double[1] }]));

        Assert.Equal(ErrorCode.ApiCallFailed, Assert.IsType<EtabsMcpException>(exception.InnerException).Code);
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
        public IReadOnlyList<ConcreteColumnDesignSummary> ConcreteColumnSummaries { get; init; } = [];

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);

        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            ConcreteReadCalls++;
            FrameName = frameName;
            return ConcreteReadFailure is null
                ? Task.FromResult(ConcreteColumnSummaries)
                : Task.FromException<IReadOnlyList<ConcreteColumnDesignSummary>>(ConcreteReadFailure);
        }
    }
}
