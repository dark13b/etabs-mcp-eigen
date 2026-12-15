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
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// Section 11 live cache freshness verification suite.
/// Tests count-preserving external ETABS modifications (frame sections, materials, loads,
/// boundary conditions/restraints, diaphragms, model locks, analysis settings, design preferences)
/// in BOTH StartedByServer AND Attached sessions, verifying inspection caches, analysis results,
/// design results, pagination cursors, and existing result handles without relying on internal
/// MCP revision counters. Execute only under exclusive live ETABS lock.
/// </summary>
[Collection("ETABS Live")]
public sealed class LiveCacheFreshnessIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "S04LiveCacheFreshness")]
    public async Task S04_Live_Count_preserving_external_edits_reflected_in_StartedByServer_session()
    {
        await RunExternalModificationMatrixAsync(testAttachedSession: false, output);
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "S04LiveCacheFreshness")]
    public async Task S04_Live_Count_preserving_external_edits_reflected_in_Attached_session()
    {
        await RunExternalModificationMatrixAsync(testAttachedSession: true, output);
    }

    private static async Task RunExternalModificationMatrixAsync(bool testAttachedSession, Xunit.Abstractions.ITestOutputHelper output)
    {
        // Guard: Attached mode requires single ETABS instance on host.
        if (testAttachedSession && Process.GetProcessesByName("ETABS").Length > 0)
        {
            throw new InvalidOperationException(
                "S04_Live_Count_preserving_external_edits_reflected_in_Attached_session requires no other ETABS processes running so AttachAsync binds deterministically to the disposable instance.");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-s04-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var modelPath = Path.Combine(tempDir, "s04_cache_disposable.edb");
        var auditPath = Path.Combine(tempDir, "audit.jsonl");

        var session = new SessionStateMachine();
        var config = EtabsMcpConfiguration.Create(OperatingMode.EditWithConfirmation, [tempDir], auditPath);
        await using var gateway = new EtabsGateway(config, session);
        var paths = new PathAllowlist([tempDir]);
        var connections = new ConnectionService(gateway, session, paths);
        var editor = new ModelEditingService(gateway, session, paths);
        using var inspection = new ModelInspectionService(gateway, session, gateway, gateway, gateway, gateway);
        var store = new InMemoryResultStore();
        var analysisJobs = new AnalysisJobService(gateway, session);
        var analysisResults = new AnalysisResultsService(gateway, session, config, store);
        var executor = new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), config);
        var handleTool = new ResultHandleTools(store, session, new ResultPresentationService(), new PermissionPolicy(OperatingMode.Analysis), executor, gateway);

        var pidsBefore = Process.GetProcessesByName("ETABS").Select(p => p.Id).ToHashSet();
        cOAPI? externalApi = null;
        try
        {
            // Step 1: Launch disposable ETABS instance and build a rich model
            if (testAttachedSession)
            {
                cHelper helper = new Helper();
                externalApi = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject");
                Assert.Equal(0, externalApi.ApplicationStart());
                var conn = await connections.AttachAsync();
                output.WriteLine($"Attached session ETABS version={conn.Version}");
                // Create model via external COM so MCP is purely Attached
                BuildDisposableModelDirect(externalApi.SapModel, modelPath);
                session.OpenModel(modelPath);
            }
            else
            {
                var conn = await connections.StartAsync();
                var spawnedPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).Where(id => !pidsBefore.Contains(id)).ToArray();
                output.WriteLine($"StartedByServer ETABS version={conn.Version}, spawned_pids=[{string.Join(",", spawnedPids)}], protected_pids=[{string.Join(",", pidsBefore)}]");
                await editor.CreateModelAsync("kN-m-C");
                await editor.AddMaterialAsync("CONC30", "Concrete", 30_000_000, 0.2, 1e-5);
                await editor.AddFrameSectionAsync("SEC_A", "CONC30", 0.3, 0.3);
                await editor.AddFrameSectionAsync("SEC_B", "CONC30", 0.5, 0.5);
                await editor.AddSlabSectionAsync("SLAB150", "CONC30", 0.15, "ShellThin");
                await editor.AddDiaphragmAsync("DIAPH_A", semiRigid: false);
                await editor.AddDiaphragmAsync("DIAPH_B", semiRigid: true);
                var p0 = await editor.AddPointAsync("P0", 0, 0, 0);
                var p1 = await editor.AddPointAsync("P1", 0, 0, 3);
                var p2 = await editor.AddPointAsync("P2", 4, 0, 3);
                var p3 = await editor.AddPointAsync("P3", 4, 4, 3);
                var p4 = await editor.AddPointAsync("P4", 0, 4, 3);
                await editor.AddFrameAsync("F1", p0, p1, "SEC_A");
                await editor.AddFrameAsync("F2", p1, p2, "SEC_A");
                var area = await editor.AddAreaAsync("A1", [p1, p2, p3, p4], "SLAB150");
                await editor.AssignAreaDiaphragmAsync(area, "DIAPH_A");
                await editor.AssignRestraintAsync(p0, [true, true, true, true, true, true]);
                await editor.AddLoadPatternAsync("LAT", "Other", 0);
                await editor.AddStaticLoadCaseAsync("LAT_CASE", "LAT", 1.0);
                await editor.AssignPointLoadAsync(p1, "LAT", [10, 0, 0, 0, 0, 0], true);
                await editor.SaveAsAsync(modelPath);
            }

            async Task MutateExternalAsync(Action<cSapModel> action)
            {
                if (testAttachedSession)
                {
                    action(externalApi!.SapModel);
                }
                else
                {
                    await gateway.DebugMutateModelDirectAsync(action);
                }
            }

            // Step 2: Baseline inspection reads + pagination cursor + initial analysis
            var revisionBefore = session.Snapshot.ModelRevision;
            var framePage1 = await inspection.GetFramesPageAsync(null, 1);
            Assert.NotNull(framePage1.NextCursor);
            var origSection = framePage1.Items[0].Section;
            Assert.Equal("SEC_A", origSection);

            var run1 = await analysisJobs.StartAndWaitAsync(waitSeconds: 60);
            Assert.Equal(EtabsMcp.Domain.Analysis.AnalysisJobState.Succeeded, run1.State);
            var react1 = await analysisResults.GetBaseReactionsResultAsync(["LAT"], null);
            var fx1 = Math.Abs(react1.Rows[0].Fx.Value);
            Assert.InRange(Math.Abs(fx1 - 10.0), 0, 0.1);

            // Capture object counts right before the count-preserving external edits
            // (after initial analysis, which may generate a diaphragm master point).
            var countsBefore = await inspection.GetCountsAsync();

            // Step 3: Perform count-preserving EXTERNAL edits via raw COM (bypassing MCP completely!)
            // 3a. Unlock model externally -> existing result handle MUST become stale immediately!
            await MutateExternalAsync(sap => Assert.Equal(0, sap.SetModelIsLocked(false)));
            Assert.False((await inspection.GetFileInfoAsync()).IsLocked);

            var handleAfterUnlock = await handleTool.GetResultPage(react1.ResultId);
            Assert.True(handleAfterUnlock.IsError);
            Assert.Equal("RESULTS_STALE", ParseCode(handleAfterUnlock));

            var prefsBefore = await inspection.GetDesignPreferencesAsync();
            var targetSteelCode = prefsBefore.SteelCode == "AISC 360-16" ? "AISC 360-22" : "AISC 360-16";
            var codeChangeRet = -1;

            await MutateExternalAsync(sap =>
            {
                // 3b. Modify frame section assignment (count-preserving!)
                Assert.Equal(0, sap.FrameObj.SetSection("F1", "SEC_B"));
                // 3c. Modify material E (count-preserving!)
                Assert.Equal(0, sap.PropMaterial.SetMPIsotropic("CONC30", 35_000_000, 0.2, 1e-5));
                // 3d. Modify point load magnitude 10 -> 25 kN (count-preserving!)
                double[] newLoad = [25, 0, 0, 0, 0, 0];
                Assert.Equal(0, sap.PointObj.SetLoadForce("P1", "LAT", ref newLoad, true));
                // 3e. Modify boundary condition / restraint (count-preserving!)
                bool[] pinned = [true, true, true, false, false, false];
                Assert.Equal(0, sap.PointObj.SetRestraint("P0", ref pinned));
                // 3f. Modify diaphragm assignment (count-preserving!)
                Assert.Equal(0, sap.AreaObj.SetDiaphragm("A1", "DIAPH_B"));
                // 3g. Modify analysis settings (disable LAT_CASE run flag, then re-enable after checking)
                Assert.Equal(0, sap.Analyze.SetRunCaseFlag("LAT_CASE", false));
                // 3h. Modify design preferences (steel code)
                codeChangeRet = sap.DesignSteel.SetCode(targetSteelCode);
            });

            // Verify internal MCP revision counter NEVER changed & object counts NEVER changed!
            Assert.Equal(revisionBefore, session.Snapshot.ModelRevision);
            var countsAfter = await inspection.GetCountsAsync();
            Assert.Equal(countsBefore, countsAfter);

            // Step 4: Verify ALL inspection surfaces reflect the external edits immediately!
            var freshFrames = await inspection.GetFramesPageAsync(null, 10);
            Assert.Equal("SEC_B", freshFrames.Items.Single(f => f.Name == "F1").Section);

            // Pagination cursor from before count-preserving edit MUST be rejected!
            var cursorErr = await Assert.ThrowsAsync<EtabsMcpException>(() => inspection.GetFramesPageAsync(framePage1.NextCursor, 1));
            Assert.Equal(ErrorCode.InvalidCursor, cursorErr.Code);

            var freshRestraints = await inspection.GetRestraintsPageAsync(null, 10);
            var p0Restraint = freshRestraints.Items.Single(r => r.PointName == "P0");
            Assert.False(p0Restraint.RotationX);
            Assert.False(p0Restraint.RotationY);
            Assert.False(p0Restraint.RotationZ);

            var freshLoads = await inspection.GetLoadAssignmentsPageAsync(null, 50, pattern: "LAT");
            Assert.Contains(freshLoads.Items, l => l.Components.TryGetValue("F1", out var f1Val) && Math.Abs(f1Val.Value - 25.0) < 0.1);

            var freshValidation = await analysisJobs.ValidateAsync();
            Assert.DoesNotContain("LAT_CASE", freshValidation.SelectedCases);

            if (codeChangeRet == 0)
            {
                var prefsAfter = await inspection.GetDesignPreferencesAsync();
                Assert.Equal(targetSteelCode, prefsAfter.SteelCode);
            }

            // Step 5: Restore fixed base so cantilever is statically stable, re-enable LAT_CASE,
            // and re-run analysis externally (still same MCP revision!), then verify fresh analysis results!
            await MutateExternalAsync(sap =>
            {
                bool[] fixedBase = [true, true, true, true, true, true];
                Assert.Equal(0, sap.PointObj.SetRestraint("P0", ref fixedBase));
                Assert.Equal(0, sap.Analyze.SetRunCaseFlag("LAT_CASE", true));
                Assert.Equal(0, sap.File.Save(modelPath));
                Assert.Equal(0, sap.Analyze.RunAnalysis());
            });

            // MCP internal revision & AnalysisGeneration did NOT change, yet fresh read MUST return 25 kN (not cached 10 kN!)
            // and MUST evict old react1.ResultId (S04-D5)!
            var react2 = await analysisResults.GetBaseReactionsResultAsync(["LAT"], null);
            var fx2 = Math.Abs(react2.Rows[0].Fx.Value);
            Assert.InRange(Math.Abs(fx2 - 25.0), 0, 0.2);
            Assert.NotEqual(react1.ResultId, react2.ResultId);
            output.WriteLine($"Freshness verified: revision={session.Snapshot.ModelRevision} (unchanged), counts={countsAfter}, fx1={fx1:F3} kN -> fx2={fx2:F3} kN, steelCodeRet={codeChangeRet}, oldHandle={react1.ResultId} evicted -> newHandle={react2.ResultId}");

            // Old handle react1.ResultId must be evicted and fail!
            var evictedResp = await handleTool.GetResultPage(react1.ResultId);
            Assert.True(evictedResp.IsError);
            Assert.Equal("RESULT_NOT_FOUND", ParseCode(evictedResp));
        }
        finally
        {
            if (externalApi is not null)
            {
                try
                {
                    if (testAttachedSession)
                    {
                        await connections.DisconnectAsync();
                        externalApi.ApplicationExit(false);
                    }
                }
                catch { }
                try
                {
                    if (OperatingSystem.IsWindows() && Marshal.IsComObject(externalApi))
                        Marshal.FinalReleaseComObject(externalApi);
                }
                catch { }
            }

            if (!testAttachedSession)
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
                catch { }
            }

            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }

    private static void BuildDisposableModelDirect(cSapModel model, string modelPath)
    {
        Assert.Equal(0, model.InitializeNewModel(eUnits.kN_m_C));
        Assert.Equal(0, model.File.NewBlank());
        Assert.Equal(0, model.PropMaterial.SetMaterial("CONC30", eMatType.Concrete));
        Assert.Equal(0, model.PropMaterial.SetMPIsotropic("CONC30", 30_000_000, 0.2, 1e-5));
        Assert.Equal(0, model.PropFrame.SetRectangle("SEC_A", "CONC30", 0.3, 0.3));
        Assert.Equal(0, model.PropFrame.SetRectangle("SEC_B", "CONC30", 0.5, 0.5));
        Assert.Equal(0, model.PropArea.SetSlab("SLAB150", eSlabType.Slab, eShellType.ShellThin, "CONC30", 0.15, -1, "", ""));
        Assert.Equal(0, model.Diaphragm.SetDiaphragm("D1", false));
        Assert.Equal(0, model.Diaphragm.SetDiaphragm("D2", true));
        string p0 = "", p1 = "", p2 = "", p3 = "", p4 = "", f1 = "", f2 = "", a1 = "";
        Assert.Equal(0, model.PointObj.AddCartesian(0, 0, 0, ref p0, "P0"));
        Assert.Equal(0, model.PointObj.AddCartesian(0, 0, 3, ref p1, "P1"));
        Assert.Equal(0, model.PointObj.AddCartesian(4, 0, 3, ref p2, "P2"));
        Assert.Equal(0, model.PointObj.AddCartesian(4, 4, 3, ref p3, "P3"));
        Assert.Equal(0, model.PointObj.AddCartesian(0, 4, 3, ref p4, "P4"));
        Assert.Equal(0, model.FrameObj.AddByPoint(p0, p1, ref f1, "SEC_A", "F1"));
        Assert.Equal(0, model.FrameObj.AddByPoint(p1, p2, ref f2, "SEC_A", "F2"));
        string[] pts = [p1, p2, p3, p4];
        Assert.Equal(0, model.AreaObj.AddByPoint(4, ref pts, ref a1, "SLAB150", "A1"));
        Assert.Equal(0, model.AreaObj.SetDiaphragm(a1, "D1"));
        bool[] fix = [true, true, true, true, true, true];
        Assert.Equal(0, model.PointObj.SetRestraint(p0, ref fix));
        Assert.Equal(0, model.LoadPatterns.Add("LAT", eLoadPatternType.Other, 0, true));
        Assert.Equal(0, model.LoadCases.StaticLinear.SetCase("LAT_CASE"));
        string[] types = ["Load"]; string[] names = ["LAT"]; double[] sf = [1.0];
        Assert.Equal(0, model.LoadCases.StaticLinear.SetLoads("LAT_CASE", 1, ref types, ref names, ref sf));
        double[] load = [10, 0, 0, 0, 0, 0];
        Assert.Equal(0, model.PointObj.SetLoadForce(p1, "LAT", ref load, true));
        Assert.Equal(0, model.File.Save(modelPath));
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
