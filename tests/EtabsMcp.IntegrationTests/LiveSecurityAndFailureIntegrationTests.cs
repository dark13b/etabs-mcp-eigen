using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ETABSv1;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Etabs.Threading;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// Section 10 live disposable-model security, mutation safety, and failure-mode verification suite.
/// Launches dedicated disposable ETABS 22 instances in temp directories and never touches any
/// pre-existing user ETABS process. Execute only under exclusive live ETABS lock.
/// </summary>
[Collection("ETABS Live")]
public sealed class LiveSecurityAndFailureIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "S04LiveSecurity")]
    public async Task S04_Live_ChangeSet_locks_stale_tokens_duplicates_partial_failure_and_handle_invalidation()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-s04-sec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var modelPath = Path.Combine(tempDir, "s04_disposable.edb");
        var auditPath = Path.Combine(tempDir, "audit.jsonl");

        var session = new SessionStateMachine();
        var config = EtabsMcpConfiguration.Create(OperatingMode.EditWithConfirmation, [tempDir], auditPath);
        await using var gateway = new EtabsGateway(config, session);
        var paths = new PathAllowlist([tempDir]);
        var connections = new ConnectionService(gateway, session, paths);
        var editor = new ModelEditingService(gateway, session, paths);
        var tokens = new ConfirmationTokenStore();
        var changes = new ChangeSetService(gateway, gateway, session, paths, tokens);
        var store = new InMemoryResultStore();
        var analysisJobs = new AnalysisJobService(gateway, session);
        var analysisResults = new AnalysisResultsService(gateway, session, config, store);
        var executor = new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), config);

        var pidsBefore = Process.GetProcessesByName("ETABS").Select(p => p.Id).ToHashSet();
        try
        {
            var conn = await connections.StartAsync();
            Assert.StartsWith("22.", conn.Version, StringComparison.Ordinal);
            var spawnedPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).Where(id => !pidsBefore.Contains(id)).ToArray();
            output.WriteLine($"S04LiveSecurity test 1: ETABS version={conn.Version}, spawned_pids=[{string.Join(",", spawnedPids)}], protected_pids=[{string.Join(",", pidsBefore)}]");

            // Build disposable 2-frame cantilever model
            await editor.CreateModelAsync("kN-m-C");
            await editor.AddMaterialAsync("CONC30", "Concrete", 30_000_000, 0.2, 1e-5);
            await editor.AddFrameSectionAsync("SEC_A", "CONC30", 0.3, 0.3);
            await editor.AddFrameSectionAsync("SEC_B", "CONC30", 0.4, 0.4);
            var p0 = await editor.AddPointAsync("P0", 0, 0, 0);
            var p1 = await editor.AddPointAsync("P1", 0, 0, 3);
            var p2 = await editor.AddPointAsync("P2", 0, 0, 6);
            var f1 = await editor.AddFrameAsync("F1", p0, p1, "SEC_A");
            var f2 = await editor.AddFrameAsync("F2", p1, p2, "SEC_A");
            await editor.AssignRestraintAsync(p0, [true, true, true, true, true, true]);
            await editor.AddLoadPatternAsync("LAT", "Other", 0);
            await editor.AddStaticLoadCaseAsync("LAT_CASE", "LAT", 1.0);
            await editor.AssignPointLoadAsync(p2, "LAT", [10, 0, 0, 0, 0, 0], true);
            await editor.SaveAsAsync(modelPath);

            // 1. Model revision mismatch on preview
            var revMismatch = await Assert.ThrowsAsync<EtabsMcpException>(() => changes.PreviewAsync("cs-bad-rev", "r999", [
                new ChangeSetOperation("modify_frame_section_assignment", "op1", f1, Section: "SEC_B")
            ]));
            Assert.Equal(ErrorCode.RevisionMismatch, revMismatch.Code);

            // 2. Preview valid change set, then run analysis (which locks the model in ETABS!)
            var revBefore = session.Snapshot.ModelRevision;
            var previewForLock = await changes.PreviewAsync("cs-lock", revBefore, [
                new ChangeSetOperation("modify_frame_section_assignment", "op1", f1, Section: "SEC_B")
            ]);
            Assert.Contains("do not replace human authorization", previewForLock.ApprovalRequiredNote, StringComparison.OrdinalIgnoreCase);

            var runResult = await analysisJobs.StartAndWaitAsync(waitSeconds: 60);
            Assert.Equal(EtabsMcp.Domain.Analysis.AnalysisJobState.Succeeded, runResult.State);
            Assert.True(await gateway.IsModelLockedAsync());

            // 3. Apply while model is locked -> must fail with ModelLocked without mutating
            var lockError = await Assert.ThrowsAsync<EtabsMcpException>(() => changes.ApplyAsync("cs-lock", previewForLock.ConfirmationToken));
            Assert.Equal(ErrorCode.ModelLocked, lockError.Code);

            // 4. Read analysis result handle while locked
            var baseReactions = await analysisResults.GetBaseReactionsResultAsync(["LAT"], null);
            Assert.NotEmpty(baseReactions.Rows);

            // 5. Unauthorized InspectOnly handle probe (AUD-04): both real and fake handles -> MODE_FORBIDS_OPERATION
            var inspectHandleTool = new ResultHandleTools(
                store, session, new ResultPresentationService(), new PermissionPolicy(OperatingMode.InspectOnly), executor, gateway);
            var realInspectResp = await inspectHandleTool.GetResultPage(baseReactions.ResultId);
            var fakeInspectResp = await inspectHandleTool.GetResultPage("res_nonexistent_0000000000");
            Assert.True(realInspectResp.IsError);
            Assert.True(fakeInspectResp.IsError);
            Assert.Equal("MODE_FORBIDS_OPERATION", ParseCode(realInspectResp));
            Assert.Equal("MODE_FORBIDS_OPERATION", ParseCode(fakeInspectResp));

            // 6. Authorized get_result_page while locked succeeds and stamps historical snapshot scope
            var analysisHandleTool = new ResultHandleTools(
                store, session, new ResultPresentationService(), new PermissionPolicy(OperatingMode.Analysis), executor, gateway);
            var okHandleResp = await analysisHandleTool.GetResultPage(baseReactions.ResultId);
            Assert.NotEqual(true, okHandleResp.IsError);
            using (var doc = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(okHandleResp.Content)).Text))
            {
                Assert.Equal(ResultHandleTools.HistoricalSnapshotScope, doc.RootElement.GetProperty("result_snapshot_scope").GetString());
            }

            // 7. UncertainMutationState gate + Heartbeat does NOT auto-reconcile (AUD-13)
            session.MarkMutationUncertain();
            Assert.True(await connections.HeartbeatAsync());
            Assert.True(session.Snapshot.MutationStateUncertain);

            var uncertainHandleResp = await analysisHandleTool.GetResultPage(baseReactions.ResultId);
            Assert.True(uncertainHandleResp.IsError);
            Assert.Equal("RESULT_STALE", ParseCode(uncertainHandleResp));

            var blockedPreview = await Assert.ThrowsAsync<EtabsMcpException>(() => changes.PreviewAsync("cs-blocked", session.Snapshot.ModelRevision, [
                new ChangeSetOperation("modify_frame_section_assignment", "op1", f1, Section: "SEC_B")
            ]));
            Assert.Equal(ErrorCode.UncertainMutationState, blockedPreview.Code);

            // Explicit reconciliation via OpenModelAsync (reloading known saved .edb) clears the gate and unlocks model
            await connections.OpenModelAsync(modelPath);
            Assert.False(session.Snapshot.MutationStateUncertain);

            // 8. Replaying stale token from before OpenModelAsync fails with RevisionMismatch/ConfirmationRequired
            var staleTokenErr = await Assert.ThrowsAsync<EtabsMcpException>(() => changes.ApplyAsync("cs-lock", previewForLock.ConfirmationToken));
            Assert.True(staleTokenErr.Code is ErrorCode.RevisionMismatch or ErrorCode.ConfirmationRequired);

            // Unlock the reopened analyzed model before previewing the next valid change set
            await gateway.DebugMutateModelDirectAsync(sap => Assert.Equal(0, sap.SetModelIsLocked(false)));

            // 9. Apply valid change set + verify duplicate apply with same token is rejected
            var previewValid = await changes.PreviewAsync("cs-apply", session.Snapshot.ModelRevision, [
                new ChangeSetOperation("modify_frame_section_assignment", "op1", f1, Section: "SEC_B")
            ]);
            var applied = await changes.ApplyAsync("cs-apply", previewValid.ConfirmationToken);
            Assert.Equal("SEC_B", await gateway.GetFrameSectionAsync(f1));
            Assert.True(File.Exists(applied.BackupPath));

            var duplicateErr = await Assert.ThrowsAsync<EtabsMcpException>(() => changes.ApplyAsync("cs-apply", previewValid.ConfirmationToken));
            Assert.Equal(ErrorCode.ConfirmationRequired, duplicateErr.Code);

            // 10. Restore backup restores SEC_A
            await changes.RestoreBackupAsync(applied.BackupPath);
            Assert.Equal("SEC_A", await gateway.GetFrameSectionAsync(f1));
        }
        finally
        {
            try
            {
                if (session.Snapshot.State == SessionConnectionState.ModelOpen)
                {
                    var closeToken = await connections.PrepareCloseAsync();
                    await connections.CloseAsync(false, closeToken.Token);
                }
                else if (session.Snapshot.State == SessionConnectionState.Connected)
                {
                    await connections.CloseAsync(false);
                }
            }
            catch
            {
                // Best-effort cleanup
            }

            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "S04LiveSecurity")]
    public async Task S04_Live_Unexpected_ETABS_shutdown_and_reconnection_after_failure()
    {
        var pidsBefore = Process.GetProcessesByName("ETABS").Select(p => p.Id).ToHashSet();
        var session = new SessionStateMachine();
        await using var gateway = new EtabsGateway(session: session);
        var connections = new ConnectionService(gateway, session);

        int? spawnedPid = null;
        try
        {
            var firstConn = await connections.StartAsync();
            Assert.StartsWith("22.", firstConn.Version, StringComparison.Ordinal);
            Assert.True(await connections.HeartbeatAsync());

            var newPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).Where(id => !pidsBefore.Contains(id)).ToArray();
            Assert.Single(newPids);
            spawnedPid = newPids[0];
            output.WriteLine($"S04LiveSecurity test 2: ETABS version={firstConn.Version}, killing dedicated PID={spawnedPid}, protected_pids=[{string.Join(",", pidsBefore)}]");

            // Simulate unexpected ETABS crash/shutdown by terminating ONLY our newly spawned PID
            using (var proc = Process.GetProcessById(spawnedPid.Value))
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(10_000);
            }
            spawnedPid = null;

            // Heartbeat must detect loss, release dead COM RCW (S04-D7), and transition to ConnectionLost
            var alive = await connections.HeartbeatAsync();
            Assert.False(alive);
            Assert.Equal(SessionConnectionState.ConnectionLost, session.Snapshot.State);

            // Reconnection after failure must succeed cleanly on the same gateway/connection service!
            var secondConn = await connections.StartAsync();
            var reconnectedPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).Where(id => !pidsBefore.Contains(id)).ToArray();
            output.WriteLine($"S04LiveSecurity test 2: reconnected ETABS version={secondConn.Version}, reconnected_pids=[{string.Join(",", reconnectedPids)}]");
            Assert.StartsWith("22.", secondConn.Version, StringComparison.Ordinal);
            Assert.Equal(SessionConnectionState.Connected, session.Snapshot.State);
            Assert.True(await connections.HeartbeatAsync());

            await connections.CloseAsync(false);
            Assert.Equal(SessionConnectionState.Disconnected, session.Snapshot.State);
        }
        finally
        {
            if (spawnedPid.HasValue)
            {
                try
                {
                    using var proc = Process.GetProcessById(spawnedPid.Value);
                    if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }
    }

    private static string ParseCode(CallToolResult result)
    {
        using var doc = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        return doc.RootElement.GetProperty("code").GetString()!;
    }

    private sealed class DiscardAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
