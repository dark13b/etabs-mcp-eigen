using System.Diagnostics;
using System.Text.Json;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace EtabsMcp.IntegrationTests;

[Collection("ETABS Live")]
public sealed class Wave21LiveExplicitPidAttachTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task Wave21B_Live_Explicit_Pid_Attachment_MultiInstanceRefusal_And_Freshness()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "etabs-mcp-live-w21");
        Directory.CreateDirectory(tempRoot);
        var modelPath = Path.Combine(tempRoot, $"w21_attach_{Guid.NewGuid():N}.edb");

        var baselinePids = Process.GetProcessesByName("ETABS").Select(p => p.Id).ToHashSet();
        output.WriteLine($"Baseline ETABS PIDs: [{string.Join(", ", baselinePids)}]");

        await using var hostGateway = new EtabsGateway();
        await using var attachGateway = new EtabsGateway();
        int? spawnedPid = null;

        try
        {
            // 1. Spawn disposable ETABS instance
            var hostSession = new SessionStateMachine();
            var hostConnections = new ConnectionService(hostGateway, hostSession, new PathAllowlist([tempRoot]));
            var hostInfo = await hostConnections.StartAsync();
            output.WriteLine($"Started disposable ETABS v{hostInfo.Version}");

            var afterPids = Process.GetProcessesByName("ETABS");
            Process? spawnedProc = null;
            try
            {
                spawnedProc = afterPids.FirstOrDefault(p => !baselinePids.Contains(p.Id));
                Assert.NotNull(spawnedProc);
                spawnedPid = spawnedProc!.Id;
                var startTimeUtc = new DateTimeOffset(spawnedProc.StartTime.ToUniversalTime(), TimeSpan.Zero);
                output.WriteLine($"Disposable ETABS PID={spawnedPid}, StartTimeUtc={startTimeUtc:O}");

                // 2. Build a small model on the disposable host and run analysis
                await hostGateway.CreateModelAsync("kN-m-C");
                await hostGateway.AddIsotropicMaterialAsync("CONC_W21", "Concrete", 30_000_000, 0.2, 1e-5);
                await hostGateway.AddRectangularFrameSectionAsync("SEC_INIT", "CONC_W21", 0.4, 0.3);
                await hostGateway.AddRectangularFrameSectionAsync("SEC_GUI_EDITED", "CONC_W21", 0.5, 0.4);
                await hostGateway.AddLoadPatternAsync("DEAD_W21", "Dead", 1.0);
                await hostGateway.AddStaticLoadCaseAsync("DEAD_W21", "DEAD_W21", 1.0);
                var p1 = await hostGateway.AddPointAsync("P1", 0, 0, 0);
                var p2 = await hostGateway.AddPointAsync("P2", 0, 0, 3.0);
                await hostGateway.AssignRestraintAsync(p1, [true, true, true, true, true, true]);
                var frameName = await hostGateway.AddFrameAsync("F_ATTACH", p1, p2, "SEC_INIT");
                await hostGateway.AssignPointLoadAsync(p2, "DEAD_W21", [0, 0, -50, 0, 0, 0], replace: true);
                await hostGateway.SaveAsAsync(modelPath);
                await hostGateway.RunAnalysisAsync();
                output.WriteLine($"Model saved & analyzed: {modelPath} (frame={frameName})");

                // 3. Set up independent attach client
                var attachSession = new SessionStateMachine();
                var attachConnections = new ConnectionService(attachGateway, attachSession, new PathAllowlist([tempRoot]));
                var attachInspection = new ModelInspectionService(attachGateway, attachSession, attachGateway, attachGateway, attachGateway);
                var resultStore = new InMemoryResultStore();
                var attachResults = new AnalysisResultsService(attachGateway, attachSession, resultStore: resultStore);

                // 3a. Multi-instance refusal when processId is omitted (if user ETABS is also running)
                if (baselinePids.Count >= 1)
                {
                    var multiErr = await Assert.ThrowsAsync<EtabsMcpException>(() => attachConnections.AttachAsync());
                    Assert.Equal(ErrorCode.MultipleEtabsInstances, multiErr.Code);
                    Assert.Contains(spawnedPid.Value.ToString(), multiErr.Message, StringComparison.Ordinal);
                    output.WriteLine($"[PASS] Multi-instance refusal without PID: {multiErr.Message}");
                }

                // 3b. Wrong PID rejected
                var wrongPidErr = await Assert.ThrowsAsync<EtabsMcpException>(() => attachConnections.AttachAsync(processId: 999999));
                Assert.Equal(ErrorCode.AttachFailed, wrongPidErr.Code);
                output.WriteLine($"[PASS] Wrong PID rejected: {wrongPidErr.Message}");

                // 3c. PID reuse (wrong start time) rejected
                var reuseErr = await Assert.ThrowsAsync<EtabsMcpException>(() =>
                    attachConnections.AttachAsync(processId: spawnedPid.Value, expectedStartTimeUtc: startTimeUtc.AddHours(-2)));
                Assert.Equal(ErrorCode.AttachFailed, reuseErr.Code);
                Assert.Contains("PID reuse", reuseErr.Message, StringComparison.OrdinalIgnoreCase);
                output.WriteLine($"[PASS] PID reuse start-time mismatch rejected: {reuseErr.Message}");

                // 3d. POSITIVE LIVE EXPLICIT PID ATTACHMENT via GetObjectProcess!
                var attachedInfo = await attachConnections.AttachAsync(processId: spawnedPid.Value, expectedStartTimeUtc: startTimeUtc);
                Assert.StartsWith("22.", attachedInfo.Version, StringComparison.Ordinal);
                Assert.Equal(spawnedPid.Value, attachedInfo.ProcessId);
                Assert.NotNull(attachedInfo.ModelPath);
                Assert.Equal(Path.GetFullPath(modelPath), Path.GetFullPath(attachedInfo.ModelPath!), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(ConnectionOwnership.Attached, attachSession.Snapshot.Ownership);
                Assert.Equal(spawnedPid.Value, attachSession.Snapshot.AttachedProcessId);
                output.WriteLine($"[PASS] Explicit PID attach succeeded: PID={attachedInfo.ProcessId}, Model={attachedInfo.ModelPath}, Version={attachedInfo.Version}");

                // 3e. Verify live read on attached instance sees SEC_INIT
                var framesBefore = await attachInspection.GetFramesPageAsync(null, 50);
                var frameBefore = Assert.Single(framesBefore.Items, f => f.Name == frameName);
                Assert.Equal("SEC_INIT", frameBefore.Section);
                output.WriteLine($"[PASS] Attached read verified frame '{frameName}' section='{frameBefore.Section}'");

                // 3f. Read analysis results, store historical handle, verify ResultHandleTools marks it historical
                // Mark analysis fresh for this attached session's handle test
                attachSession.StartAnalysis();
                attachSession.CompleteAnalysis();
                var stored = await attachResults.GetBaseReactionsResultAsync(["DEAD_W21"], null);
                Assert.NotEmpty(stored.Rows);
                var initialFz = stored.Rows[0].Fz.Value;
                output.WriteLine($"[PASS] Attached base reaction read: Fz={initialFz:F3} kN (handle={stored.ResultId})");

                var binding = new ResultBinding(
                    attachSession.Snapshot.ModelInstanceId!,
                    attachSession.Snapshot.ModelRevision,
                    ResultFamily.BaseReactions,
                    attachSession.Snapshot.AnalysisGeneration);

                var config = EtabsMcpConfiguration.Create(
                    OperatingMode.Analysis,
                    [tempRoot],
                    Path.Combine(tempRoot, "audit.jsonl"));
                var executor = new ToolExecutor(new ServerSession(), attachSession, new NoopAuditLog(), config);
                var handleTools = new ResultHandleTools(
                    resultStore,
                    attachSession,
                    new ResultPresentationService(),
                    new PermissionPolicy(OperatingMode.Analysis),
                    executor,
                    attachGateway);

                var page1 = await handleTools.GetResultPage(stored.ResultId);
                Assert.False(page1.IsError);
                var page1Text = ((TextContentBlock)page1.Content[0]).Text;
                using (var doc = JsonDocument.Parse(page1Text))
                {
                    Assert.Equal(
                        ResultHandleTools.HistoricalSnapshotScope,
                        doc.RootElement.GetProperty("result_snapshot_scope").GetString());
                }
                output.WriteLine("[PASS] Historical result handle tagged with historical_snapshot_re_query_to_verify_current");

                // 3g. External GUI/COM edit: unlock model & mutate frame section SEC_INIT -> SEC_GUI_EDITED
                await hostGateway.DebugMutateModelDirectAsync(sapModel =>
                {
                    Assert.Equal(0, sapModel.SetModelIsLocked(false));
                    Assert.Equal(0, sapModel.FrameObj.SetSection(frameName, "SEC_GUI_EDITED"));
                });

                var framesAfter = await attachInspection.GetFramesPageAsync(null, 50);
                var frameAfter = Assert.Single(framesAfter.Items, f => f.Name == frameName);
                Assert.Equal("SEC_GUI_EDITED", frameAfter.Section);
                output.WriteLine($"[PASS] External GUI/COM edit immediately visible on attached instance: section='{frameAfter.Section}'");

                // Historical result handle MUST now fail closed with RESULTS_STALE because model is unlocked
                var stalePage = await handleTools.GetResultPage(stored.ResultId);
                Assert.True(stalePage.IsError);
                var staleText = ((TextContentBlock)stalePage.Content[0]).Text;
                Assert.Contains("RESULTS_STALE", staleText, StringComparison.Ordinal);
                output.WriteLine("[PASS] Historical result handle rejected with RESULTS_STALE after external unlock");

                // 3h. External reanalysis -> fresh query reflects new results and evicts superseded handle
                await hostGateway.DebugMutateModelDirectAsync(sapModel =>
                {
                    double[] loads = [0, 0, -100, 0, 0, 0];
                    Assert.Equal(0, sapModel.PointObj.SetLoadForce(p2, "DEAD_W21", ref loads, true));
                });
                await hostGateway.RunAnalysisAsync();
                var stored2 = await attachResults.GetBaseReactionsResultAsync(["DEAD_W21"], null);
                Assert.NotEmpty(stored2.Rows);
                var updatedFz = stored2.Rows[0].Fz.Value;
                Assert.True(Math.Abs(updatedFz - initialFz) > 10.0, $"Expected Fz change after external reanalysis (initial={initialFz}, updated={updatedFz})");
                Assert.NotEqual(stored.ResultId, stored2.ResultId);
                Assert.Throws<EtabsMcpException>(() => resultStore.GetById<EtabsMcp.Domain.Analysis.BaseReactionResult>(stored.ResultId, ResultFamily.BaseReactions, binding));
                output.WriteLine($"[PASS] External reanalysis updated Fz ({initialFz:F3} -> {updatedFz:F3} kN) and evicted superseded handle ({stored.ResultId} -> {stored2.ResultId})");

                // 3i. Process termination detection on heartbeat + post-exit attach rejection
                await hostGateway.CloseAsync(false);
                var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
                while (DateTimeOffset.UtcNow < deadline)
                {
                    try
                    {
                        using var check = Process.GetProcessById(spawnedPid.Value);
                        if (check.HasExited) break;
                    }
                    catch (ArgumentException)
                    {
                        break;
                    }

                    await Task.Delay(250);
                }

                var alive = await attachConnections.HeartbeatAsync();
                Assert.False(alive);
                Assert.Equal(SessionConnectionState.ConnectionLost, attachSession.Snapshot.State);
                output.WriteLine("[PASS] Process termination detected by HeartbeatAsync -> ConnectionLost");

                var postExitErr = await Assert.ThrowsAsync<EtabsMcpException>(() => attachConnections.AttachAsync(processId: spawnedPid.Value));
                Assert.Equal(ErrorCode.AttachFailed, postExitErr.Code);
                output.WriteLine($"[PASS] Post-termination attach rejected: {postExitErr.Message}");
            }
            finally
            {
                foreach (var p in afterPids) p.Dispose();
            }
        }
        finally
        {
            if (spawnedPid.HasValue)
            {
                try
                {
                    using var leftover = Process.GetProcessById(spawnedPid.Value);
                    if (!leftover.HasExited)
                    {
                        leftover.Kill(entireProcessTree: true);
                        leftover.WaitForExit(5000);
                    }
                }
                catch
                {
                    // Already exited.
                }
            }

            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    private sealed class NoopAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
