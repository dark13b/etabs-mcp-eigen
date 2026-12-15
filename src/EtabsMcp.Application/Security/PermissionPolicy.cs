using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Security;

namespace EtabsMcp.Application.Security;

public sealed class PermissionPolicy(OperatingMode mode)
{
    public OperatingMode Mode { get; } = mode;

    public void Demand(PermissionOperation operation)
    {
        var requiredMode = operation switch
        {
            PermissionOperation.ReadStatus => OperatingMode.InspectOnly,
            PermissionOperation.AttachEtabs => OperatingMode.InspectOnly,
            PermissionOperation.Disconnect => OperatingMode.InspectOnly,
            PermissionOperation.ReadAnalysisResults => OperatingMode.Analysis,
            PermissionOperation.StartEtabs => OperatingMode.Analysis,
            PermissionOperation.CloseServerOwnedEtabs => OperatingMode.Analysis,
            PermissionOperation.CloseAttachedEtabs => OperatingMode.FullLocalControl,
            PermissionOperation.OpenModelOnServerOwned => OperatingMode.Analysis,
            PermissionOperation.OpenModelOnAttached => OperatingMode.EditWithConfirmation,
            PermissionOperation.RunAnalysis => OperatingMode.Analysis,
            PermissionOperation.EditModel => OperatingMode.EditWithConfirmation,
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
        };

        if (Mode < requiredMode)
        {
            throw new EtabsMcpException(
                ErrorCode.ModeForbidsOperation,
                $"Operating mode {Mode} forbids {operation}; {requiredMode} or stronger is required.");
        }
    }
}
