using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Security;

public static class CloseSafetyPolicy
{
    public static void DemandSafeUnconfirmedClose(SessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Ownership != ConnectionOwnership.StartedByServer)
        {
            throw new EtabsMcpException(
                ErrorCode.ModeForbidsOperation,
                "The server will not close an ETABS instance it did not start.");
        }

        if (snapshot.State != SessionConnectionState.Connected || snapshot.ModelPath is not null)
        {
            throw new EtabsMcpException(
                ErrorCode.ConfirmationRequired,
                "Closing ETABS while a model is open requires a revision-bound confirmation token.");
        }
    }

}
