using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class Wave2WorkflowsTests
{
    // -----------------------------------------------------------------------
    // E1 — Bounded Analysis & Design Waiting
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Analysis_StartAndWaitAsync_returns_completed_result_without_polling()
    {
        var session = OpenModelSession();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new ControllableAnalysisGateway(gate.Task);
        var service = new AnalysisJobService(gateway, session);

        var waitTask = service.StartAndWaitAsync(waitSeconds: 5);
        gate.SetResult();
        var result = await waitTask;

        Assert.Equal(AnalysisJobState.Succeeded, result.State);
        Assert.False(result.TimedOutWaiting);
        Assert.NotNull(result.CompletedUtc);
        Assert.Equal(1, gateway.RunCount);
        Assert.True(session.Snapshot.ResultsFresh);
    }

    [Fact]
    public async Task Analysis_WaitAsync_returns_running_with_timed_out_waiting_when_still_running()
    {
        var session = OpenModelSession();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new ControllableAnalysisGateway(gate.Task);
        var service = new AnalysisJobService(gateway, session);

        var started = service.Start();
        var timedOut = await service.WaitAsync(started.JobId, TimeSpan.FromMilliseconds(30));

        Assert.Equal(AnalysisJobState.Running, timedOut.State);
        Assert.True(timedOut.TimedOutWaiting);
        Assert.Null(timedOut.Error);
        Assert.Equal(1, gateway.RunCount);

        // Job continues to completion without failing.
        gate.SetResult();
        var completed = await service.GetAndWaitAsync(started.JobId, waitSeconds: 5);
        Assert.Equal(AnalysisJobState.Succeeded, completed.State);
        Assert.False(completed.TimedOutWaiting);
    }

    [Fact]
    public async Task Analysis_waitSeconds_rejects_out_of_range_values()
    {
        var session = OpenModelSession();
        var service = new AnalysisJobService(new ControllableAnalysisGateway(Task.CompletedTask), session);

        var neg = await Assert.ThrowsAsync<EtabsMcpException>(() => service.StartAndWaitAsync(waitSeconds: -1));
        var high = await Assert.ThrowsAsync<EtabsMcpException>(() => service.StartAndWaitAsync(waitSeconds: 61));

        Assert.Equal(ErrorCode.InvalidFilter, neg.Code);
        Assert.Equal(ErrorCode.InvalidFilter, high.Code);
    }

    [Fact]
    public async Task Analysis_WaitAsync_honors_caller_cancellation_without_failing_job()
    {
        var session = OpenModelSession();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new ControllableAnalysisGateway(gate.Task);
        var service = new AnalysisJobService(gateway, session);

        var started = service.Start();
        using var callerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetAndWaitAsync(started.JobId, waitSeconds: 10, callerCts.Token));

        Assert.Equal(AnalysisJobState.Running, service.Get(started.JobId).State);
        gate.SetResult();
        var completed = await service.GetAndWaitAsync(started.JobId, waitSeconds: 5);
        Assert.Equal(AnalysisJobState.Succeeded, completed.State);
    }

    [Fact]
    public async Task Design_StartAndWaitAsync_and_bounded_timeout_work_without_polling()
    {
        var session = OpenFreshResultsSession();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new ControllableDesignGateway(gate.Task);
        var service = new DesignJobService(gateway, session);

        var started = service.Start("steel");
        var timedOut = await service.WaitAsync(started.JobId, TimeSpan.FromMilliseconds(30));

        Assert.Equal(DesignJobState.Running, timedOut.State);
        Assert.True(timedOut.TimedOutWaiting);
        Assert.Equal(1, gateway.RunCount);

        gate.SetResult();
        var completed = await service.GetAndWaitAsync(started.JobId, waitSeconds: 5);
        Assert.Equal(DesignJobState.Succeeded, completed.State);
        Assert.False(completed.TimedOutWaiting);
        Assert.True(completed.ResultsAvailable);
    }

    [Fact]
    public async Task Design_waitSeconds_rejects_out_of_range_values()
    {
        var session = OpenFreshResultsSession();
        var service = new DesignJobService(new ControllableDesignGateway(Task.CompletedTask), session);

        var ex = await Assert.ThrowsAsync<EtabsMcpException>(() => service.StartAndWaitAsync("concrete", waitSeconds: 65));
        Assert.Equal(ErrorCode.InvalidFilter, ex.Code);
    }

    // -----------------------------------------------------------------------
    // E2 — Typed Batch Model Creation (create_model_batch)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Batch_creation_orders_dependencies_deterministically_and_completes()
    {
        var session = ConnectedSession();
        var editor = new RecordingModelEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");

        // Deliberately scrambled input order: loads/combos before geometry before sections before materials.
        var operations = new[]
        {
            BatchModelOperation.SetMassSource(true, false, true, ["DEAD"], [1.0]),
            BatchModelOperation.AssignPointLoad("P2", "DEAD", [0, 0, -25, 0, 0, 0]),
            BatchModelOperation.AssignAreaLoad("A1", "DEAD", [5.0]),
            BatchModelOperation.AddLoadCombo("ULS", 0, ["DL"], [1.4]),
            BatchModelOperation.AddLoadCase("DL", "DEAD", 1.0),
            BatchModelOperation.AddLoadPattern("DEAD", "Dead", 1.0),
            BatchModelOperation.AssignDiaphragm("A1", "D1"),
            BatchModelOperation.AssignRestraint("P1", [true, true, true, true, true, true]),
            BatchModelOperation.AddArea("A1", ["P1", "P2", "P3"], "S200"),
            BatchModelOperation.AddFrame("F1", "P1", "P2", "B300x500"),
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddPoint("P2", 5, 0, 0),
            BatchModelOperation.AddPoint("P3", 5, 5, 0),
            BatchModelOperation.AddStories(["Story1"], [3.5]),
            BatchModelOperation.AddSlabSection("S200", "C30", 0.2, "ShellThin"),
            BatchModelOperation.AddFrameSection("B300x500", "C30", 0.5, 0.3),
            BatchModelOperation.AddDiaphragm("D1", false),
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5)
        };

        var result = await service.ExecuteBatchAsync(operations);

        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Equal(operations.Length, result.RequestedCount);
        Assert.Equal(operations.Length, result.AppliedCount);
        Assert.Null(result.FailedStepIndex);
        Assert.Null(result.Error);

        // Verify dependency order in recorded editor calls (skip index 0 which is CreateModel).
        var ops = editor.Calls.Skip(1).ToArray();
        Assert.True(Array.IndexOf(ops, "material:C30") < Array.IndexOf(ops, "frame_section:B300x500"));
        Assert.True(Array.IndexOf(ops, "material:C30") < Array.IndexOf(ops, "slab_section:S200"));
        Assert.True(Array.IndexOf(ops, "stories:Story1") < Array.IndexOf(ops, "point:P1"));
        Assert.True(Array.IndexOf(ops, "point:P2") < Array.IndexOf(ops, "frame:F1"));
        Assert.True(Array.IndexOf(ops, "frame_section:B300x500") < Array.IndexOf(ops, "frame:F1"));
        Assert.True(Array.IndexOf(ops, "point:P3") < Array.IndexOf(ops, "area:A1"));
        Assert.True(Array.IndexOf(ops, "area:A1") < Array.IndexOf(ops, "assign_diaphragm:A1->D1"));
        Assert.True(Array.IndexOf(ops, "point:P1") < Array.IndexOf(ops, "restraint:P1"));
        Assert.True(Array.IndexOf(ops, "load_pattern:DEAD") < Array.IndexOf(ops, "load_case:DL"));
        Assert.True(Array.IndexOf(ops, "load_case:DL") < Array.IndexOf(ops, "load_combo:ULS"));
        Assert.True(Array.IndexOf(ops, "load_pattern:DEAD") < Array.IndexOf(ops, "point_load:P2"));
        Assert.True(Array.IndexOf(ops, "load_pattern:DEAD") < Array.IndexOf(ops, "mass_source"));
    }

    [Fact]
    public async Task Batch_creation_validates_all_errors_before_any_mutation()
    {
        var session = ConnectedSession();
        var editor = new RecordingModelEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");
        var callsBeforeBatch = editor.Calls.Count;

        var invalidBatch = new[]
        {
            new BatchModelOperation("drop_database"),
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5), // duplicate
            BatchModelOperation.AddFrameSection("B1", "MISSING_MAT", 0.5, 0.3), // missing ref
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddPoint("P2", 0, 0, 0), // coincident with P1
            BatchModelOperation.AddFrame("F1", "P1", "P2", "B1") // zero-length geometry
        };

        var result = await service.ExecuteBatchAsync(invalidBatch);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(callsBeforeBatch, editor.Calls.Count); // ZERO mutations!
        Assert.NotNull(result.ValidationErrors);
        Assert.Contains(result.ValidationErrors, e => e.Message.Contains("Unsupported batch operation"));
        Assert.Contains(result.ValidationErrors, e => e.Message.Contains("Duplicate material"));
        Assert.Contains(result.ValidationErrors, e => e.Message.Contains("MISSING_MAT"));
        Assert.Contains(result.ValidationErrors, e => e.Message.Contains("zero length"));
    }

    [Fact]
    public async Task Batch_creation_honestly_reports_partial_mutation_on_mid_batch_failure()
    {
        var session = ConnectedSession();
        var editor = new RecordingModelEditor { FailOnCall = "frame:F1" };
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");

        var batch = new[]
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddFrameSection("B1", "C30", 0.5, 0.3),
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddPoint("P2", 4, 0, 0),
            BatchModelOperation.AddFrame("F1", "P1", "P2", "B1")
        };

        var result = await service.ExecuteBatchAsync(batch);

        Assert.Equal(BatchExecutionStatus.PartialMutation, result.Status);
        Assert.Equal(5, result.RequestedCount);
        Assert.Equal(4, result.AppliedCount);
        Assert.Equal(4, result.FailedStepIndex);
        Assert.Equal("add_frame", result.FailedOp);
        Assert.NotNull(result.AppliedSteps);
        Assert.Equal(4, result.AppliedSteps.Count);
    }

    [Fact]
    public async Task Batch_creation_rejects_existing_opened_model_outside_create_model_session()
    {
        var session = OpenModelSession(); // opened existing model, NOT create_model
        var editor = new RecordingModelEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));

        var ex = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.ExecuteBatchAsync([BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5)]));

        Assert.Equal(ErrorCode.InvalidSessionState, ex.Code);
        Assert.Empty(editor.Calls);
    }

    // -----------------------------------------------------------------------
    // E3 — Multi-Object Analysis & Design Results + Revision-Cached DesignCode
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Multi_frame_forces_returns_governing_first_and_result_id_handle()
    {
        var session = OpenFreshResultsSession();
        var store = new InMemoryResultStore(ResultStoreOptions.Default);
        var gateway = new MultiObjectResultsGateway();
        var service = new AnalysisResultsService(gateway, session, resultStore: store);
        var presentation = new ResultPresentationService();

        var stored = await service.GetFrameForcesResultAsync(null, ["F1", "F2", "F3"], ["DEAD"], null);

        Assert.Equal(3, stored.RowCount);
        Assert.False(string.IsNullOrWhiteSpace(stored.ResultId));
        // F2 has M3 = -350 kN-m (governing), F3 has 120, F1 has 40.
        Assert.Equal("F2", stored.Rows[0].ObjectName);
        Assert.Equal("F3", stored.Rows[1].ObjectName);
        Assert.Equal("F1", stored.Rows[2].ObjectName);

        var presented = presentation.Present(stored, ResultDetail.Summary, null, 25);
        Assert.Equal(stored.ResultId, presented.ResultId);
        Assert.Equal("frame_forces", presented.Kind);
    }

    [Fact]
    public async Task Multi_object_results_enforces_maximum_object_bound()
    {
        var session = OpenFreshResultsSession();
        var service = new AnalysisResultsService(new MultiObjectResultsGateway(), session);
        var tooMany = Enumerable.Range(1, AnalysisResultsService.MaxMultiObjectNames + 1).Select(i => $"F{i}").ToArray();

        var ex = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.GetFrameForcesResultAsync(null, tooMany, ["DEAD"], null));

        Assert.Equal(ErrorCode.InvalidFilter, ex.Code);
    }

    [Fact]
    public async Task Multi_frame_design_summaries_order_governing_first_and_return_result_handles()
    {
        var session = OpenFreshResultsSession();
        var service = new DesignResultsService(new MultiFrameDesignGateway(), session);

        var steel = await service.GetSteelSummaryResultAsync(null, ["B1", "B2", "B3"]);
        Assert.Equal(3, steel.RowCount);
        Assert.False(string.IsNullOrWhiteSpace(steel.ResultId));
        Assert.Equal("B2", steel.Rows[0].FrameName);
        Assert.Equal("B3", steel.Rows[1].FrameName);
        Assert.Equal("B1", steel.Rows[2].FrameName);
        Assert.All(steel.Rows, row => Assert.True(row.RequiresEngineerReview));

        var beams = await service.GetConcreteBeamSummaryResultAsync(null, ["B1", "B2"]);
        Assert.Equal("B2", beams.Rows[0].FrameName);

        var columns = await service.GetConcreteColumnSummaryResultAsync(null, ["C1", "C2"]);
        Assert.Equal("C2", columns.Rows[0].FrameName);
    }

    // -----------------------------------------------------------------------
    // Helpers & Fakes
    // -----------------------------------------------------------------------

    private static SessionStateMachine ConnectedSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        return session;
    }

    private static SessionStateMachine OpenModelSession()
    {
        var session = ConnectedSession();
        session.OpenModel(@"C:\Models\existing.edb");
        return session;
    }

    private static SessionStateMachine OpenFreshResultsSession()
    {
        var session = OpenModelSession();
        session.StartAnalysis();
        session.CompleteAnalysis();
        return session;
    }

    private sealed class ControllableAnalysisGateway(Task runTask) : IEtabsAnalysisGateway
    {
        public int RunCount { get; private set; }
        public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalysisValidationInfo(false, ["DEAD"], ["DEAD"], []));
        public Task RunAnalysisAsync(CancellationToken cancellationToken = default)
        {
            RunCount++;
            return runTask;
        }
    }

    private sealed class ControllableDesignGateway(Task runTask) : IEtabsDesignGateway
    {
        public int RunCount { get; private set; }
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default)
        {
            RunCount++;
            return runTask;
        }
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingModelEditor : IEtabsModelEditor
    {
        public List<string> Calls { get; } = [];
        public string? FailOnCall { get; init; }

        private void Record(string call)
        {
            if (string.Equals(call, FailOnCall, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"Simulated ETABS failure at {call}");
            }

            Calls.Add(call);
        }

        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) { Record($"create:{units}"); return Task.CompletedTask; }
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default) { Record($"material:{name}"); return Task.CompletedTask; }
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) { Record($"frame_section:{name}"); return Task.CompletedTask; }
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { Record($"slab_section:{name}"); return Task.CompletedTask; }
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { Record($"wall_section:{name}"); return Task.CompletedTask; }
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) { Record($"point:{name}"); return Task.FromResult(name); }
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) { Record($"frame:{name}"); return Task.FromResult(name); }
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) { Record($"area:{name}"); return Task.FromResult(name); }
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) { Record($"diaphragm:{name}"); return Task.CompletedTask; }
        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) { Record($"pier:{name}"); return Task.CompletedTask; }
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) { Record($"spandrel:{name}"); return Task.CompletedTask; }
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) { Record($"assign_diaphragm:{areaName}->{diaphragmName}"); return Task.CompletedTask; }
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) { Record($"assign_pier:{areaName}"); return Task.CompletedTask; }
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) { Record($"assign_spandrel:{areaName}"); return Task.CompletedTask; }
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) { Record($"restraint:{pointName}"); return Task.CompletedTask; }
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) { Record($"load_pattern:{name}"); return Task.CompletedTask; }
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) { Record($"grid:{name}"); return Task.CompletedTask; }
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) { Record($"stories:{string.Join(',', names)}"); return Task.CompletedTask; }
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) { Record($"load_case:{name}"); return Task.CompletedTask; }
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) { Record($"load_combo:{name}"); return Task.CompletedTask; }
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) { Record("mass_source"); return Task.CompletedTask; }
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) { Record($"point_load:{pointName}"); return Task.CompletedTask; }
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) { Record($"area_load:{areaName}"); return Task.CompletedTask; }
        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) { Record($"save:{path}"); return Task.CompletedTask; }
    }

    private sealed class MultiObjectResultsGateway : IEtabsResultsGateway
    {
        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            var m3 = frameName switch { "F2" => -350.0, "F3" => 120.0, _ => 40.0 };
            IReadOnlyList<FrameForceResult> rows =
            [
                new(frameName, new(0, "m"), frameName, new(0, "m"), cases[0], "Single", 0,
                    new(-10, "kN"), new(15, "kN"), new(0, "kN"), new(0, "kN-m"), new(0, "kN-m"), new(m3, "kN-m"))
            ];
            return Task.FromResult(rows);
        }

        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class MultiFrameDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            var ratio = frameName switch { "B2" => 0.95, "B3" => 0.72, _ => 0.41 };
            IReadOnlyList<SteelDesignSummary> rows =
            [
                new(frameName, "Beam", "W12X26", "No Messages", "COMB1", new(ratio, "ratio"), new(0.1, "ratio"),
                    new(ratio - 0.1, "ratio"), new(0.01, "ratio"), "COMB1", new(0.2, "ratio"), "COMB1", new(0.01, "ratio"), false)
            ];
            return Task.FromResult(rows);
        }

        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            var area = frameName == "B2" ? 0.0024 : 0.0012;
            IReadOnlyList<ConcreteBeamDesignSummary> rows =
            [
                new(frameName, new(0, "m"),
                    "COMB1", new(area, "m2"), new(area, "m2"), new(0.0005, "m2"), new(area, "m2"),
                    "COMB1", new(0.0010, "m2"), new(0.0010, "m2"), new(0.0005, "m2"), new(0.0010, "m2"),
                    "COMB1", new(0.0004, "m2/m"), new(0.0004, "m2/m"), new(0.0002, "m2/m"), new(0.0004, "m2/m"),
                    "COMB1", new(0, "m2"), "COMB1", new(0, "m2/m"), string.Empty, string.Empty, false)
            ];
            return Task.FromResult(rows);
        }

        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            var ratio = frameName == "C2" ? 0.88 : 0.55;
            IReadOnlyList<ConcreteColumnDesignSummary> rows =
            [
                new(frameName, 1, new(0, "m"), "COMB1", new(0.0032, "m2"), new(ratio, "ratio"),
                    "COMB1", new(0.0005, "m2/m"), "COMB1", new(0.0005, "m2/m"), string.Empty, string.Empty, false)
            ];
            return Task.FromResult(rows);
        }
    }
}
