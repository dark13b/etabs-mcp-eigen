using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class CloseSafetyPolicyTests
{
    [Fact]
    public void Open_server_owned_model_refuses_a_confirmation_derived_from_its_revision()
    {
        var snapshot = new SessionSnapshot(SessionConnectionState.ModelOpen, ConnectionOwnership.StartedByServer, @"C:\m.edb", "r9", false);
        var confirmations = new CloseConfirmationService();
        var error = Assert.Throws<EtabsMcpException>(() => confirmations.Consume(snapshot, "close:r9"));

        Assert.Equal(ErrorCode.ConfirmationRequired, error.Code);
    }

    [Fact]
    public void Prepared_close_confirmation_is_single_use_and_bound_to_the_model_instance()
    {
        var snapshot = new SessionSnapshot(SessionConnectionState.ModelOpen, ConnectionOwnership.StartedByServer, @"C:\m.edb", "r9", false, "model-a");
        var gate = new InMemoryHumanApprovalGate();
        var confirmations = new CloseConfirmationService(new ConfirmationTokenStore(approvalGate: gate));
        var confirmation = confirmations.Prepare(snapshot);
        gate.Approve(confirmation.Token);

        confirmations.Consume(snapshot, confirmation.Token);

        var reused = Assert.Throws<EtabsMcpException>(() => confirmations.Consume(snapshot, confirmation.Token));
        Assert.Equal(ErrorCode.ConfirmationRequired, reused.Code);
    }
    [Fact]
    public void Server_started_instance_without_an_open_model_can_close()
    {
        var snapshot = new SessionSnapshot(
            SessionConnectionState.Connected,
            ConnectionOwnership.StartedByServer,
            null,
            "r0",
            false);

        CloseSafetyPolicy.DemandSafeUnconfirmedClose(snapshot);
    }

    [Fact]
    public void Server_started_instance_with_an_open_model_requires_confirmation()
    {
        var snapshot = new SessionSnapshot(
            SessionConnectionState.ModelOpen,
            ConnectionOwnership.StartedByServer,
            @"C:\Models\building.edb",
            "r0",
            false);

        var error = Assert.Throws<EtabsMcpException>(() =>
            CloseSafetyPolicy.DemandSafeUnconfirmedClose(snapshot));

        Assert.Equal(ErrorCode.ConfirmationRequired, error.Code);
    }

    [Fact]
    public void Attached_instance_cannot_use_unconfirmed_close()
    {
        var snapshot = new SessionSnapshot(
            SessionConnectionState.ModelOpen,
            ConnectionOwnership.Attached,
            @"C:\Models\building.edb",
            "r0",
            false);

        var error = Assert.Throws<EtabsMcpException>(() =>
            CloseSafetyPolicy.DemandSafeUnconfirmedClose(snapshot));

        Assert.Equal(ErrorCode.ModeForbidsOperation, error.Code);
    }
}
