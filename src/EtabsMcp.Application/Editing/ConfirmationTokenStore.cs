using System.Security.Cryptography;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Editing;

public sealed class ConfirmationTokenStore(TimeProvider? clock = null, IHumanApprovalGate? approvalGate = null)
{
    private const int MaxOutstandingGrants = 100;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly IHumanApprovalGate approvalGate = approvalGate ?? FailClosedHumanApprovalGate.Instance;
    private readonly Dictionary<string, Grant> grants = new(StringComparer.Ordinal);
    private readonly object sync = new();

    public (string Token, DateTimeOffset ExpiresAt) Issue(
        string changeSetId,
        string revision,
        string modelInstanceId = "",
        string payloadDigest = "",
        string toolName = "apply_change_set",
        string modelPath = "",
        string modelFingerprint = "",
        string summary = "")
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var issuedAt = clock.GetUtcNow();
        var expiry = issuedAt.AddMinutes(10);
        var normalizedPath = CanonicalApprovalDigest.NormalizeModelPath(modelPath);
        var effectiveFingerprint = string.IsNullOrEmpty(modelFingerprint)
            ? CanonicalApprovalDigest.ComputeModelFingerprint(normalizedPath, modelInstanceId)
            : modelFingerprint;
        var tokenSha256 = CanonicalApprovalDigest.Sha256Hex(token);
        var challenge = new HumanApprovalChallenge(
            tokenSha256,
            toolName,
            changeSetId,
            payloadDigest,
            normalizedPath,
            effectiveFingerprint,
            modelInstanceId,
            revision,
            issuedAt,
            expiry,
            summary);

        lock (sync)
        {
            foreach (var expired in grants.Where(entry => entry.Value.ExpiresAt <= issuedAt).Select(entry => entry.Key).ToArray())
                grants.Remove(expired);
            if (grants.Count >= MaxOutstandingGrants)
                throw new EtabsMcpException(ErrorCode.ResponseTooLarge, $"At most {MaxOutstandingGrants} outstanding confirmation grants are allowed.");
            grants[token] = new(changeSetId, revision, modelInstanceId, payloadDigest, toolName, normalizedPath, effectiveFingerprint, expiry, challenge);
        }

        approvalGate.RegisterPendingChallenge(challenge);
        return (token, expiry);
    }

    public HumanApprovalReceipt Consume(
        string token,
        string changeSetId,
        string revision,
        string modelInstanceId = "",
        string payloadDigest = "",
        string toolName = "apply_change_set",
        string modelPath = "",
        string modelFingerprint = "")
    {
        var normalizedPath = CanonicalApprovalDigest.NormalizeModelPath(modelPath);
        var effectiveFingerprint = string.IsNullOrEmpty(modelFingerprint)
            ? CanonicalApprovalDigest.ComputeModelFingerprint(normalizedPath, modelInstanceId)
            : modelFingerprint;
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        lock (sync)
        {
            if (!grants.TryGetValue(token, out var grant))
                throw new EtabsMcpException(ErrorCode.ConfirmationRequired, "Confirmation token is invalid, expired, already used, or belongs to another model revision.");

            if (grant.ExpiresAt <= clock.GetUtcNow())
            {
                grants.Remove(token);
                throw new EtabsMcpException(ErrorCode.ConfirmationExpired, "Confirmation token has expired; preview the change set again.");
            }

            if (grant.ChangeSetId != changeSetId
                || grant.Revision != revision
                || grant.ModelInstanceId != modelInstanceId
                || grant.PayloadDigest != payloadDigest
                || grant.ToolName != toolName
                || !string.Equals(grant.ModelPath, normalizedPath, pathComparison)
                || grant.ModelFingerprint != effectiveFingerprint)
            {
                throw new EtabsMcpException(ErrorCode.ConfirmationRequired, "Confirmation token is invalid, expired, already used, or belongs to another model revision.");
            }

            // Independently verify out-of-band human approval bound to exact tool, payload digest,
            // model identity/fingerprint, model revision, and expiration BEFORE burning the single-use slot.
            var receipt = approvalGate.VerifyAndConsumeApproval(grant.Challenge, token);

            // Only burn the single-use slot once every check AND out-of-band human approval have passed;
            // a mismatched param or unapproved attempt must not invalidate the real grant.
            grants.Remove(token);
            return receipt;
        }
    }

    private sealed record Grant(
        string ChangeSetId,
        string Revision,
        string ModelInstanceId,
        string PayloadDigest,
        string ToolName,
        string ModelPath,
        string ModelFingerprint,
        DateTimeOffset ExpiresAt,
        HumanApprovalChallenge Challenge);
}
