using System.Text.Json;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class HumanApprovalSecurityTests
{
    [Fact]
    public async Task Autonomous_llm_cannot_self_approve_change_set_without_out_of_band_human_approval()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-approval-repro-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modelPath = Path.Combine(tempDir, "model.edb");
            await File.WriteAllTextAsync(modelPath, "stub-edb");

            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            session.OpenModel(modelPath);

            var gateway = new SpyChangeGateway();
            gateway.Sections["F1"] = "OLD";
            var service = new ChangeSetService(
                gateway,
                new SpyLifecycleGateway(),
                session,
                new PathAllowlist([tempDir]),
                new ConfirmationTokenStore());

            var preview = await service.PreviewAsync(
                "cs-auto",
                "r0",
                [new ChangeSetOperation("modify_frame_section_assignment", "op1", "F1", Section: "NEW")]);

            // An autonomous LLM receives preview.ConfirmationToken from the MCP tool response
            // and immediately feeds it back into apply_change_set without any human approval.
            var error = await Assert.ThrowsAsync<EtabsMcpException>(
                () => service.ApplyAsync("cs-auto", preview.ConfirmationToken));

            Assert.Equal(ErrorCode.ConfirmationRequired, error.Code);
            Assert.Equal(0, gateway.MutationCalls);
            Assert.Equal("OLD", gateway.Sections["F1"]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Autonomous_llm_cannot_self_approve_close_etabs_without_out_of_band_human_approval()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\tower.edb");

        var gateway = new SpyLifecycleGateway();
        var connections = new ConnectionService(gateway, session, new PathAllowlist([@"C:\Models"]));

        var prepared = await connections.PrepareCloseAsync(save: false);

        // An autonomous LLM receives prepared.Token from prepare_close_etabs and immediately
        // feeds it back into close_etabs without any out-of-band human approval.
        var error = await Assert.ThrowsAsync<EtabsMcpException>(
            () => connections.CloseAsync(save: false, confirmationToken: prepared.Token));

        Assert.Equal(ErrorCode.ConfirmationRequired, error.Code);
        Assert.Equal(0, gateway.CloseCalls);
    }

    [Fact]
    public async Task LocalFileHumanApprovalGate_blocks_unapproved_then_allows_single_use_after_out_of_band_approval()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-file-approval-{Guid.NewGuid():N}");
        var approvalDir = Path.Combine(tempDir, "approvals");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modelPath = Path.Combine(tempDir, "building.edb");
            await File.WriteAllTextAsync(modelPath, "initial-model-bytes");

            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            session.OpenModel(modelPath);

            var gate = new LocalFileHumanApprovalGate(approvalDir);
            var gateway = new SpyChangeGateway();
            gateway.Sections["F1"] = "OLD";
            var service = new ChangeSetService(
                gateway,
                new SpyLifecycleGateway(),
                session,
                new PathAllowlist([tempDir]),
                new ConfirmationTokenStore(approvalGate: gate));

            var preview = await service.PreviewAsync(
                "cs-local",
                "r0",
                [new ChangeSetOperation("modify_frame_section_assignment", "op1", "F1", Section: "NEW")]);

            // Pending challenge file is written for local human inspection, but does NOT authorize execution.
            var pendingFiles = Directory.GetFiles(approvalDir, "*.pending.json");
            Assert.Single(pendingFiles);
            Assert.Empty(Directory.GetFiles(approvalDir, "*.approval.json"));

            var blocked = await Assert.ThrowsAsync<EtabsMcpException>(
                () => service.ApplyAsync("cs-local", preview.ConfirmationToken));
            Assert.Equal(ErrorCode.ConfirmationRequired, blocked.Code);
            Assert.Equal(0, gateway.MutationCalls);

            // Out-of-band local human operator reads the pending challenge and writes an approval file.
            var challenge = JsonSerializer.Deserialize<HumanApprovalChallenge>(
                await File.ReadAllTextAsync(pendingFiles[0]),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
            Assert.Equal("apply_change_set", challenge.ToolName);
            Assert.Equal("cs-local", challenge.OperationId);
            Assert.Equal(preview.PayloadDigest, challenge.PayloadDigest);
            Assert.Equal("r0", challenge.ModelRevision);

            var approvalFile = LocalFileHumanApprovalGate.WriteLocalHumanApproval(
                approvalDir,
                preview.ConfirmationToken,
                challenge,
                approvedBy: "pe-engineer@workstation");
            Assert.True(File.Exists(approvalFile));

            // Now apply succeeds exactly once, and consumes/deletes the approval file.
            var applied = await service.ApplyAsync("cs-local", preview.ConfirmationToken);
            Assert.Equal(["op1"], applied.AppliedOperationIds);
            Assert.Equal("NEW", gateway.Sections["F1"]);
            Assert.False(File.Exists(approvalFile));
            Assert.Empty(Directory.GetFiles(approvalDir, "*.approval.json"));

            // Replay is blocked (single-use).
            var replay = await Assert.ThrowsAsync<EtabsMcpException>(
                () => service.ApplyAsync("cs-local", preview.ConfirmationToken));
            Assert.Equal(ErrorCode.ConfirmationRequired, replay.Code);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task External_file_modification_invalidates_model_fingerprint_and_blocks_apply()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-fingerprint-{Guid.NewGuid():N}");
        var approvalDir = Path.Combine(tempDir, "approvals");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modelPath = Path.Combine(tempDir, "model.edb");
            await File.WriteAllTextAsync(modelPath, "v1-content");

            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            session.OpenModel(modelPath);

            var gate = new LocalFileHumanApprovalGate(approvalDir);
            var gateway = new SpyChangeGateway();
            gateway.Sections["F1"] = "OLD";
            var service = new ChangeSetService(
                gateway,
                new SpyLifecycleGateway(),
                session,
                new PathAllowlist([tempDir]),
                new ConfirmationTokenStore(approvalGate: gate));

            var preview = await service.PreviewAsync(
                "cs-fp",
                "r0",
                [new ChangeSetOperation("modify_frame_section_assignment", "op1", "F1", Section: "NEW")]);

            var pendingPath = Assert.Single(Directory.GetFiles(approvalDir, "*.pending.json"));
            var challenge = JsonSerializer.Deserialize<HumanApprovalChallenge>(
                await File.ReadAllTextAsync(pendingPath),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
            LocalFileHumanApprovalGate.WriteLocalHumanApproval(approvalDir, preview.ConfirmationToken, challenge, "pe-engineer");

            // Simulate external GUI save modifying the .edb file on disk before apply_change_set runs.
            await File.WriteAllTextAsync(modelPath, "v2-modified-by-external-gui-with-different-length");

            var error = await Assert.ThrowsAsync<EtabsMcpException>(
                () => service.ApplyAsync("cs-fp", preview.ConfirmationToken));

            Assert.Equal(ErrorCode.ConfirmationRequired, error.Code);
            Assert.Equal(0, gateway.MutationCalls);
            Assert.Equal("OLD", gateway.Sections["F1"]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Close_etabs_approval_is_strictly_bound_to_save_argument_payload()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\tower.edb");

        var gate = new InMemoryHumanApprovalGate();
        var closeConfirmations = new CloseConfirmationService(new ConfirmationTokenStore(approvalGate: gate));
        var gateway = new SpyLifecycleGateway();
        var connections = new ConnectionService(gateway, session, new PathAllowlist([@"C:\Models"]), closeConfirmations);

        // Human approves closing WITH save=true.
        var prepared = await connections.PrepareCloseAsync(save: true);
        gate.Approve(prepared.Token, approvedBy: "engineer");

        // LLM tries to hijack the token with save=false (discarding unsaved work) -> MUST be rejected!
        var mismatched = await Assert.ThrowsAsync<EtabsMcpException>(
            () => connections.CloseAsync(save: false, confirmationToken: prepared.Token));
        Assert.Equal(ErrorCode.ConfirmationRequired, mismatched.Code);
        Assert.Equal(0, gateway.CloseCalls);

        // Exact approved payload (save=true) still succeeds once.
        await connections.CloseAsync(save: true, confirmationToken: prepared.Token);
        Assert.Equal(1, gateway.CloseCalls);
    }

    [Fact]
    public void LocalFileHumanApprovalGate_rejects_expired_malformed_and_blank_approver_records()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-bad-approval-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var clock = new AdjustableTimeProvider(DateTimeOffset.Parse("2026-12-14T10:00:00Z"));
            var gate = new LocalFileHumanApprovalGate(tempDir, clock);
            var store = new ConfirmationTokenStore(clock, gate);

            // 1. Malformed JSON fails closed.
            var token1 = store.Issue("cs1", "r0", "inst1", "digest1", "apply_change_set", @"C:\Models\a.edb").Token;
            var sha1 = CanonicalApprovalDigest.Sha256Hex(token1);
            var approvalPath1 = Path.Combine(tempDir, $"{sha1[..16]}.approval.json");
            File.WriteAllText(approvalPath1, "{ not valid json");
            var malformed = Assert.Throws<EtabsMcpException>(() => store.Consume(token1, "cs1", "r0", "inst1", "digest1", "apply_change_set", @"C:\Models\a.edb"));
            Assert.Equal(ErrorCode.ConfirmationRequired, malformed.Code);

            // 2. Blank approver identity fails closed.
            var pending1 = JsonSerializer.Deserialize<HumanApprovalChallenge>(
                File.ReadAllText(Path.Combine(tempDir, $"{sha1[..16]}.pending.json")),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
            var blankRecord = new HumanApprovalRecord(
                sha1, pending1.ToolName, pending1.OperationId, pending1.PayloadDigest,
                pending1.ModelPath, pending1.ModelFingerprint, pending1.ModelInstanceId, pending1.ModelRevision,
                ApprovedBy: "   ", ApprovedAtUtc: clock.GetUtcNow(), ExpiresAtUtc: pending1.ExpiresAtUtc);
            File.WriteAllText(approvalPath1, JsonSerializer.Serialize(blankRecord, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }));
            var blankErr = Assert.Throws<EtabsMcpException>(() => store.Consume(token1, "cs1", "r0", "inst1", "digest1", "apply_change_set", @"C:\Models\a.edb"));
            Assert.Equal(ErrorCode.ConfirmationRequired, blankErr.Code);

            // 3. Expired approval returns ConfirmationExpired and deletes the file.
            LocalFileHumanApprovalGate.WriteLocalHumanApproval(tempDir, token1, pending1, "engineer", clock.GetUtcNow());
            clock.Advance(TimeSpan.FromMinutes(11));
            var expired = Assert.Throws<EtabsMcpException>(() => store.Consume(token1, "cs1", "r0", "inst1", "digest1", "apply_change_set", @"C:\Models\a.edb"));
            Assert.Equal(ErrorCode.ConfirmationExpired, expired.Code);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void CanonicalApprovalDigest_is_deterministic_across_property_order_and_separates_tool_names()
    {
        var d1 = CanonicalApprovalDigest.ComputeToolPayloadDigest("apply_change_set", new { b = 2, a = 1 });
        var d2 = CanonicalApprovalDigest.ComputeToolPayloadDigest("apply_change_set", new { a = 1, b = 2 });
        var d3 = CanonicalApprovalDigest.ComputeToolPayloadDigest("close_etabs", new { a = 1, b = 2 });

        Assert.Equal(d1, d2);
        Assert.NotEqual(d1, d3);
        Assert.Equal(64, d1.Length);
    }

    [Fact]
    public void Tool_catalog_exposes_no_mcp_tool_that_grants_or_approves_human_confirmations()
    {
        var toolNames = ToolCatalogPolicy.RegisteredMinimumModes.Keys.ToArray();

        Assert.NotEmpty(toolNames);
        Assert.DoesNotContain(toolNames, name =>
            name.Contains("approve", StringComparison.OrdinalIgnoreCase)
            || name.Contains("grant", StringComparison.OrdinalIgnoreCase)
            || name.Contains("consent", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class SpyLifecycleGateway : IEtabsGateway
    {
        public int CloseCalls { get; private set; }
        public Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default)
        {
            CloseCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class SpyChangeGateway : IEtabsChangeGateway
    {
        public Dictionary<string, string> Sections { get; } = new(StringComparer.Ordinal);
        public int MutationCalls { get; private set; }
        public Task<bool> IsModelLockedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string?> GetFrameSectionAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult(Sections.TryGetValue(frameName, out var s) ? s : null);
        public Task<bool> FrameSectionExistsAsync(string sectionName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool[]?> GetPointRestraintAsync(string pointName, CancellationToken cancellationToken = default) => Task.FromResult<bool[]?>(null);
        public Task<FrameReleaseState?> GetFrameReleasesAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<FrameReleaseState?>(null);
        public Task<FrameEndOffsetState?> GetFrameEndOffsetAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<FrameEndOffsetState?>(null);
        public Task<StaticLoadCaseState?> GetStaticLoadCaseAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult<StaticLoadCaseState?>(null);
        public Task<bool> LoadPatternExistsAsync(string patternName, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<ResponseComboState?> GetResponseComboAsync(string comboName, CancellationToken cancellationToken = default) => Task.FromResult<ResponseComboState?>(null);
        public Task<bool> LinearStaticLoadCaseExistsAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SaveCurrentAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetFrameSectionAsync(string frameName, string sectionName, CancellationToken cancellationToken = default)
        {
            MutationCalls++;
            Sections[frameName] = sectionName;
            return Task.CompletedTask;
        }
        public Task SetPointRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetFrameReleasesAsync(string frameName, IReadOnlyList<bool> start, IReadOnlyList<bool> end, IReadOnlyList<double> partialStart, IReadOnlyList<double> partialEnd, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetFrameEndOffsetAsync(string frameName, FrameEndOffsetState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetStaticLoadCaseAsync(string caseName, StaticLoadCaseState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetResponseComboAsync(string comboName, ResponseComboState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteFrameAsync(string frameName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RenameFrameAsync(string frameName, string newName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsChangeAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
