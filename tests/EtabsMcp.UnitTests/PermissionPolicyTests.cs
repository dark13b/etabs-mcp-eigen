using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Security;

namespace EtabsMcp.UnitTests;

public sealed class PermissionPolicyTests
{
    [Fact]
    public void Inspect_only_allows_status_attach_and_disconnect()
    {
        var policy = new PermissionPolicy(OperatingMode.InspectOnly);

        policy.Demand(PermissionOperation.ReadStatus);
        policy.Demand(PermissionOperation.AttachEtabs);
        policy.Demand(PermissionOperation.Disconnect);
    }

    [Fact]
    public void Inspect_only_rejects_start_and_close_before_gateway_access()
    {
        var policy = new PermissionPolicy(OperatingMode.InspectOnly);

        var startError = Assert.Throws<EtabsMcpException>(() => policy.Demand(PermissionOperation.StartEtabs));
        var closeError = Assert.Throws<EtabsMcpException>(() => policy.Demand(PermissionOperation.CloseServerOwnedEtabs));

        Assert.Equal(ErrorCode.ModeForbidsOperation, startError.Code);
        Assert.Equal(ErrorCode.ModeForbidsOperation, closeError.Code);
    }

    [Fact]
    public void Inspect_only_rejects_result_reads_that_change_shared_output_selection()
    {
        var policy = new PermissionPolicy(OperatingMode.InspectOnly);

        var error = Assert.Throws<EtabsMcpException>(() => policy.Demand(PermissionOperation.ReadAnalysisResults));

        Assert.Equal(ErrorCode.ModeForbidsOperation, error.Code);
    }

    [Theory]
    [InlineData(OperatingMode.Analysis)]
    [InlineData(OperatingMode.EditWithConfirmation)]
    [InlineData(OperatingMode.FullLocalControl)]
    public void Analysis_or_stronger_mode_allows_server_owned_lifecycle(OperatingMode mode)
    {
        var policy = new PermissionPolicy(mode);

        policy.Demand(PermissionOperation.StartEtabs);
        policy.Demand(PermissionOperation.CloseServerOwnedEtabs);
    }

    [Theory]
    [InlineData(OperatingMode.InspectOnly)]
    [InlineData(OperatingMode.Analysis)]
    [InlineData(OperatingMode.EditWithConfirmation)]
    public void Only_full_local_control_can_request_attached_instance_close(OperatingMode mode)
    {
        var policy = new PermissionPolicy(mode);

        var error = Assert.Throws<EtabsMcpException>(() => policy.Demand(PermissionOperation.CloseAttachedEtabs));

        Assert.Equal(ErrorCode.ModeForbidsOperation, error.Code);
    }
}
