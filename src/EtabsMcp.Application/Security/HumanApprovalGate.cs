using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Security;

public sealed record HumanApprovalChallenge(
    string ChallengeTokenSha256,
    string ToolName,
    string OperationId,
    string PayloadDigest,
    string ModelPath,
    string ModelFingerprint,
    string ModelInstanceId,
    string ModelRevision,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string Summary);

public sealed record HumanApprovalRecord(
    string ChallengeTokenSha256,
    string ToolName,
    string OperationId,
    string PayloadDigest,
    string ModelPath,
    string ModelFingerprint,
    string ModelInstanceId,
    string ModelRevision,
    string ApprovedBy,
    DateTimeOffset ApprovedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public sealed record HumanApprovalReceipt(
    string ApprovedBy,
    DateTimeOffset ApprovedAtUtc,
    string ChallengeTokenSha256);

public interface IHumanApprovalGate
{
    void RegisterPendingChallenge(HumanApprovalChallenge challenge);

    HumanApprovalReceipt VerifyAndConsumeApproval(HumanApprovalChallenge expected, string confirmationToken);
}

public static class CanonicalApprovalDigest
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    public static string Sha256Hex(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    public static string ComputeToolPayloadDigest(string toolName, object arguments)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            throw new ArgumentException("Tool name must be non-empty.", nameof(toolName));
        }

        var rawNode = JsonSerializer.SerializeToNode(new
        {
            tool = toolName.Trim(),
            args = arguments
        }, SerializerOptions);

        var canonicalNode = CanonicalizeNode(rawNode);
        var canonicalJson = canonicalNode?.ToJsonString(new JsonSerializerOptions { WriteIndented = false }) ?? "null";
        return Sha256Hex(canonicalJson);
    }

    public static string NormalizeModelPath(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(modelPath.Trim());
        }
        catch
        {
            return modelPath.Trim();
        }
    }

    public static string ComputeModelFingerprint(string? modelPath, string? modelInstanceId)
    {
        var normalizedPath = NormalizeModelPath(modelPath);
        var normalizedInstance = modelInstanceId?.Trim() ?? string.Empty;

        if (!string.IsNullOrEmpty(normalizedPath) && File.Exists(normalizedPath))
        {
            try
            {
                var info = new FileInfo(normalizedPath);
                var descriptor = string.Create(
                    CultureInfo.InvariantCulture,
                    $"file|{normalizedPath.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
                return Sha256Hex(descriptor);
            }
            catch
            {
                // Fall back to path + instance binding if file metadata cannot be queried.
            }
        }

        var fallbackDescriptor = $"session|{normalizedPath.ToUpperInvariant()}|{normalizedInstance}";
        return Sha256Hex(fallbackDescriptor);
    }

    private static JsonNode? CanonicalizeNode(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
            {
                var sorted = new JsonObject();
                foreach (var property in obj.OrderBy(item => item.Key, StringComparer.Ordinal))
                {
                    sorted[property.Key] = CanonicalizeNode(property.Value);
                }

                return sorted;
            }
            case JsonArray array:
            {
                var canonicalArray = new JsonArray();
                foreach (var item in array)
                {
                    canonicalArray.Add(CanonicalizeNode(item));
                }

                return canonicalArray;
            }
            default:
                return node.DeepClone();
        }
    }
}

/// <summary>
/// Default fail-closed approval gate when no out-of-band human approval channel is configured.
/// Prevents an autonomous LLM from self-approving destructive operations using only tokens
/// returned over the MCP protocol.
/// </summary>
public sealed class FailClosedHumanApprovalGate : IHumanApprovalGate
{
    public static FailClosedHumanApprovalGate Instance { get; } = new();

    public void RegisterPendingChallenge(HumanApprovalChallenge challenge)
    {
    }

    public HumanApprovalReceipt VerifyAndConsumeApproval(HumanApprovalChallenge expected, string confirmationToken)
    {
        throw new EtabsMcpException(
            ErrorCode.ConfirmationRequired,
            $"Out-of-band human approval is required for '{expected.ToolName}' (operation '{expected.OperationId}'). " +
            "Confirmation tokens returned by MCP tools verify payload/revision integrity only and cannot self-approve protected operations.");
    }
}

/// <summary>
/// Out-of-band local file-backed human approval gate.
/// Pending requests are written to <c>&lt;tokenSha256Prefix&gt;.pending.json</c> for human inspection,
/// while execution requires an operator-created <c>&lt;tokenSha256Prefix&gt;.approval.json</c> file
/// matching the exact tool, canonical payload digest, model identity/fingerprint, model revision,
/// and expiration. No MCP tool writes approval files.
/// </summary>
public sealed class LocalFileHumanApprovalGate : IHumanApprovalGate
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    private readonly string approvalDirectory;
    private readonly TimeProvider clock;
    private readonly object sync = new();

    public LocalFileHumanApprovalGate(string approvalDirectory, TimeProvider? clock = null)
    {
        if (string.IsNullOrWhiteSpace(approvalDirectory) || !Path.IsPathFullyQualified(approvalDirectory))
        {
            throw new ArgumentException("Approval directory must be an absolute path.", nameof(approvalDirectory));
        }

        this.approvalDirectory = Path.GetFullPath(approvalDirectory);
        this.clock = clock ?? TimeProvider.System;
    }

    public string ApprovalDirectory => approvalDirectory;

    public void RegisterPendingChallenge(HumanApprovalChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        lock (sync)
        {
            EnsureSafeDirectory();
            var pendingPath = GetPendingFilePath(challenge.ChallengeTokenSha256);
            EnsureNotReparsePoint(pendingPath);
            var json = JsonSerializer.Serialize(challenge, JsonOptions);
            File.WriteAllText(pendingPath, json, Encoding.UTF8);
        }
    }

    public HumanApprovalReceipt VerifyAndConsumeApproval(HumanApprovalChallenge expected, string confirmationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (string.IsNullOrWhiteSpace(confirmationToken))
        {
            throw new EtabsMcpException(
                ErrorCode.ConfirmationRequired,
                $"Out-of-band human approval is required for '{expected.ToolName}'.");
        }

        var tokenSha256 = CanonicalApprovalDigest.Sha256Hex(confirmationToken);
        if (!FixedTimeEqualsHex(tokenSha256, expected.ChallengeTokenSha256))
        {
            throw new EtabsMcpException(
                ErrorCode.ConfirmationRequired,
                "Confirmation token does not match the pending human approval challenge.");
        }

        lock (sync)
        {
            if (!Directory.Exists(approvalDirectory))
            {
                throw MissingApprovalException(expected, GetApprovalFilePath(tokenSha256));
            }

            EnsureSafeDirectory();
            var approvalPath = GetApprovalFilePath(tokenSha256);
            if (!File.Exists(approvalPath))
            {
                throw MissingApprovalException(expected, approvalPath);
            }

            EnsureNotReparsePoint(approvalPath);

            HumanApprovalRecord? record;
            try
            {
                var content = File.ReadAllText(approvalPath, Encoding.UTF8);
                record = JsonSerializer.Deserialize<HumanApprovalRecord>(content, JsonOptions);
            }
            catch (Exception)
            {
                throw new EtabsMcpException(
                    ErrorCode.ConfirmationRequired,
                    "Local human approval record is unreadable or malformed; operation refused (fail-closed).");
            }

            if (record is null)
            {
                throw new EtabsMcpException(
                    ErrorCode.ConfirmationRequired,
                    "Local human approval record is empty; operation refused (fail-closed).");
            }

            var now = clock.GetUtcNow();
            if (now >= record.ExpiresAtUtc || now >= expected.ExpiresAtUtc)
            {
                TryDeleteFile(approvalPath);
                TryDeleteFile(GetPendingFilePath(tokenSha256));
                throw new EtabsMcpException(
                    ErrorCode.ConfirmationExpired,
                    "Local human approval has expired; preview the operation again and re-approve locally.");
            }

            ValidateRecordBinding(record, expected, tokenSha256);

            // Atomically consume the single-use approval file by moving then deleting it.
            var consumedPath = $"{approvalPath}.consumed-{Guid.NewGuid():N}";
            try
            {
                File.Move(approvalPath, consumedPath);
                TryDeleteFile(consumedPath);
                TryDeleteFile(GetPendingFilePath(tokenSha256));
            }
            catch (FileNotFoundException)
            {
                throw new EtabsMcpException(
                    ErrorCode.ConfirmationRequired,
                    "Local human approval has already been consumed; each approval is single-use.");
            }
            catch (Exception)
            {
                throw new EtabsMcpException(
                    ErrorCode.ConfirmationRequired,
                    "Local human approval could not be atomically consumed; operation refused (fail-closed).");
            }

            return new HumanApprovalReceipt(record.ApprovedBy, record.ApprovedAtUtc, tokenSha256);
        }
    }

    /// <summary>
    /// Out-of-band local host / operator helper to record explicit human approval for a pending challenge.
    /// This method is NEVER exposed as an MCP tool.
    /// </summary>
    public static string WriteLocalHumanApproval(
        string approvalDirectory,
        string confirmationToken,
        HumanApprovalChallenge challenge,
        string approvedBy,
        DateTimeOffset? approvedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(approvalDirectory) || !Path.IsPathFullyQualified(approvalDirectory))
        {
            throw new ArgumentException("Approval directory must be an absolute path.", nameof(approvalDirectory));
        }

        if (string.IsNullOrWhiteSpace(approvedBy))
        {
            throw new ArgumentException("Approver identity must be non-empty.", nameof(approvedBy));
        }

        Directory.CreateDirectory(approvalDirectory);
        var tokenSha256 = CanonicalApprovalDigest.Sha256Hex(confirmationToken);
        var record = new HumanApprovalRecord(
            tokenSha256,
            challenge.ToolName,
            challenge.OperationId,
            challenge.PayloadDigest,
            challenge.ModelPath,
            challenge.ModelFingerprint,
            challenge.ModelInstanceId,
            challenge.ModelRevision,
            approvedBy.Trim(),
            approvedAtUtc ?? DateTimeOffset.UtcNow,
            challenge.ExpiresAtUtc);

        var path = Path.Combine(Path.GetFullPath(approvalDirectory), $"{tokenSha256[..16]}.approval.json");
        File.WriteAllText(path, JsonSerializer.Serialize(record, JsonOptions), Encoding.UTF8);
        return path;
    }

    internal static void ValidateRecordBinding(HumanApprovalRecord record, HumanApprovalChallenge expected, string tokenSha256)
    {
        if (string.IsNullOrWhiteSpace(record.ApprovedBy))
        {
            throw new EtabsMcpException(
                ErrorCode.ConfirmationRequired,
                "Human approval record must specify a non-empty approver identity.");
        }

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!FixedTimeEqualsHex(record.ChallengeTokenSha256, tokenSha256)
            || !string.Equals(record.ToolName, expected.ToolName, StringComparison.Ordinal)
            || !string.Equals(record.OperationId, expected.OperationId, StringComparison.Ordinal)
            || !string.Equals(record.PayloadDigest, expected.PayloadDigest, StringComparison.Ordinal)
            || !string.Equals(CanonicalApprovalDigest.NormalizeModelPath(record.ModelPath), CanonicalApprovalDigest.NormalizeModelPath(expected.ModelPath), pathComparison)
            || !string.Equals(record.ModelFingerprint, expected.ModelFingerprint, StringComparison.Ordinal)
            || !string.Equals(record.ModelInstanceId, expected.ModelInstanceId, StringComparison.Ordinal)
            || !string.Equals(record.ModelRevision, expected.ModelRevision, StringComparison.Ordinal))
        {
            throw new EtabsMcpException(
                ErrorCode.ConfirmationRequired,
                "Human approval record does not match the exact tool, payload digest, model identity/fingerprint, or model revision.");
        }
    }

    private string GetApprovalFilePath(string tokenSha256) =>
        Path.Combine(approvalDirectory, $"{tokenSha256[..16]}.approval.json");

    private string GetPendingFilePath(string tokenSha256) =>
        Path.Combine(approvalDirectory, $"{tokenSha256[..16]}.pending.json");

    private void EnsureSafeDirectory()
    {
        if (!Directory.Exists(approvalDirectory))
        {
            Directory.CreateDirectory(approvalDirectory);
        }

        EnsureNotReparsePoint(approvalDirectory);
    }

    private static void EnsureNotReparsePoint(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return;
        }

        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ConfirmationRequired,
                "Approval storage refuses symlinks or reparse points (fail-closed).");
        }
    }

    private static EtabsMcpException MissingApprovalException(HumanApprovalChallenge expected, string approvalPath) =>
        new(
            ErrorCode.ConfirmationRequired,
            $"Out-of-band human approval is required before executing '{expected.ToolName}' (operation '{expected.OperationId}'). " +
            $"Confirmation tokens returned by MCP tools do not grant human authorization. Record local human approval at '{Path.GetFileName(approvalPath)}' and retry.");

    private static bool FixedTimeEqualsHex(string left, string right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
        {
            return false;
        }

        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length
            && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of consumed/expired approval files.
        }
    }
}

/// <summary>
/// Thread-safe in-memory out-of-band human approval gate for unit tests and trusted local hosts.
/// Never auto-approves; callers must explicitly invoke <see cref="Approve"/> out-of-band.
/// </summary>
public sealed class InMemoryHumanApprovalGate(TimeProvider? clock = null) : IHumanApprovalGate
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, HumanApprovalChallenge> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HumanApprovalRecord> approvals = new(StringComparer.Ordinal);
    private readonly object sync = new();

    public void RegisterPendingChallenge(HumanApprovalChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        lock (sync)
        {
            pending[challenge.ChallengeTokenSha256] = challenge;
        }
    }

    public HumanApprovalChallenge? GetPendingChallenge(string confirmationToken)
    {
        var tokenSha256 = CanonicalApprovalDigest.Sha256Hex(confirmationToken);
        lock (sync)
        {
            return pending.TryGetValue(tokenSha256, out var challenge) ? challenge : null;
        }
    }

    public void Approve(string confirmationToken, string approvedBy = "local-engineer")
    {
        if (string.IsNullOrWhiteSpace(approvedBy))
        {
            throw new ArgumentException("Approver identity must be non-empty.", nameof(approvedBy));
        }

        var tokenSha256 = CanonicalApprovalDigest.Sha256Hex(confirmationToken);
        lock (sync)
        {
            if (!pending.TryGetValue(tokenSha256, out var challenge))
            {
                throw new InvalidOperationException("No pending challenge exists for the supplied confirmation token.");
            }

            approvals[tokenSha256] = new HumanApprovalRecord(
                tokenSha256,
                challenge.ToolName,
                challenge.OperationId,
                challenge.PayloadDigest,
                challenge.ModelPath,
                challenge.ModelFingerprint,
                challenge.ModelInstanceId,
                challenge.ModelRevision,
                approvedBy.Trim(),
                clock.GetUtcNow(),
                challenge.ExpiresAtUtc);
        }
    }

    public void ApproveRecord(HumanApprovalRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (sync)
        {
            approvals[record.ChallengeTokenSha256] = record;
        }
    }

    public HumanApprovalReceipt VerifyAndConsumeApproval(HumanApprovalChallenge expected, string confirmationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (string.IsNullOrWhiteSpace(confirmationToken))
        {
            throw new EtabsMcpException(
                ErrorCode.ConfirmationRequired,
                $"Out-of-band human approval is required for '{expected.ToolName}'.");
        }

        var tokenSha256 = CanonicalApprovalDigest.Sha256Hex(confirmationToken);
        lock (sync)
        {
            if (!approvals.TryGetValue(tokenSha256, out var record))
            {
                throw new EtabsMcpException(
                    ErrorCode.ConfirmationRequired,
                    $"Out-of-band human approval is required before executing '{expected.ToolName}' (operation '{expected.OperationId}'). " +
                    "Autonomous self-approval via MCP tool calls is forbidden.");
            }

            var now = clock.GetUtcNow();
            if (now >= record.ExpiresAtUtc || now >= expected.ExpiresAtUtc)
            {
                approvals.Remove(tokenSha256);
                pending.Remove(tokenSha256);
                throw new EtabsMcpException(
                    ErrorCode.ConfirmationExpired,
                    "Human approval has expired; preview the operation again and re-approve.");
            }

            LocalFileHumanApprovalGate.ValidateRecordBinding(record, expected, tokenSha256);

            approvals.Remove(tokenSha256);
            pending.Remove(tokenSha256);
            return new HumanApprovalReceipt(record.ApprovedBy, record.ApprovedAtUtc, tokenSha256);
        }
    }
}
