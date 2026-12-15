using EtabsMcp.Application.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Security;

public sealed class CloseConfirmationService(ConfirmationTokenStore? tokens = null)
{
    private const string ToolName = "close_etabs";
    private const string ChangeSetId = "close_etabs";
    private readonly ConfirmationTokenStore tokens = tokens ?? new ConfirmationTokenStore();

    public (string Token, DateTimeOffset ExpiresAt) Prepare(SessionSnapshot snapshot, bool save = false)
    {
        DemandLoadedServerOwnedModel(snapshot);
        var modelInstanceId = snapshot.ModelInstanceId ?? string.Empty;
        var modelPath = CanonicalApprovalDigest.NormalizeModelPath(snapshot.ModelPath);
        var modelFingerprint = CanonicalApprovalDigest.ComputeModelFingerprint(modelPath, modelInstanceId);
        var payloadDigest = CanonicalApprovalDigest.ComputeToolPayloadDigest(ToolName, new { save });
        return tokens.Issue(
            ChangeSetId,
            snapshot.ModelRevision,
            modelInstanceId,
            payloadDigest,
            toolName: ToolName,
            modelPath: modelPath,
            modelFingerprint: modelFingerprint,
            summary: $"Close server-owned ETABS instance (save={save}) for model '{modelPath}' revision '{snapshot.ModelRevision}'.");
    }

    public HumanApprovalReceipt Consume(SessionSnapshot snapshot, string? token, bool save = false)
    {
        DemandLoadedServerOwnedModel(snapshot);
        var modelInstanceId = snapshot.ModelInstanceId ?? string.Empty;
        var modelPath = CanonicalApprovalDigest.NormalizeModelPath(snapshot.ModelPath);
        var modelFingerprint = CanonicalApprovalDigest.ComputeModelFingerprint(modelPath, modelInstanceId);
        var payloadDigest = CanonicalApprovalDigest.ComputeToolPayloadDigest(ToolName, new { save });
        return tokens.Consume(
            token ?? string.Empty,
            ChangeSetId,
            snapshot.ModelRevision,
            modelInstanceId,
            payloadDigest,
            toolName: ToolName,
            modelPath: modelPath,
            modelFingerprint: modelFingerprint);
    }

    private static void DemandLoadedServerOwnedModel(SessionSnapshot snapshot)
    {
        if (snapshot.Ownership != ConnectionOwnership.StartedByServer)
            throw new EtabsMcpException(ErrorCode.ModeForbidsOperation, "The server will not close an ETABS instance it did not start.");
        if (snapshot.State != SessionConnectionState.ModelOpen)
            throw new EtabsMcpException(ErrorCode.ConfirmationRequired, "Preparing a close confirmation requires an open model.");
    }
}
