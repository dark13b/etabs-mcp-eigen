using ETABSv1;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

public sealed class Wave16RemainingDefectsTests
{
    // =========================================================================
    // AUD-09: Coalesced request cancellation handling
    // =========================================================================

    [Fact]
    public async Task AUD09_ModelInspectionService_Cancelling_one_of_two_coalesced_callers_does_not_cancel_the_other()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;

        var targeted = new GatedInspectionReader(async ct =>
        {
            observedToken = ct;
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return [new StoryInfo("Story1", new Quantity(3.5, EngineeringUnit.Meter), new Quantity(3.5, EngineeringUnit.Meter), true, null)];
        });

        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(new UnusedFullReader(), session, targeted, targeted, targeted, targeted);

        using var ctsA = new CancellationTokenSource();
        using var ctsB = new CancellationTokenSource();

        var taskA = service.GetStoriesAsync(ctsA.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var taskB = service.GetStoriesAsync(ctsB.Token);

        ctsA.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => taskA);
        Assert.False(observedToken.IsCancellationRequested);

        release.SetResult();
        var storiesB = await taskB;
        Assert.Single(storiesB);
        Assert.Equal("Story1", storiesB[0].Name);
        Assert.Equal(1, targeted.StoriesCalls);
    }

    [Fact]
    public async Task AUD09_ModelInspectionService_Cancelling_sole_caller_cancels_underlying_reader_token()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var underlyingCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var targeted = new GatedInspectionReader(async ct =>
        {
            ct.Register(() => underlyingCancelled.TrySetResult());
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        });

        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(new UnusedFullReader(), session, targeted, targeted, targeted, targeted);

        using var cts = new CancellationTokenSource();
        var task = service.GetStoriesAsync(cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        await underlyingCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AUD09_AnalysisResultsService_Cancelling_caller_A_does_not_cancel_coalesced_caller_B()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;

        var gateway = new GatedResultsGateway(async ct =>
        {
            observedToken = ct;
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return
            [
                new BaseReactionResult(
                    "DEAD", "Single", 1,
                    new CanonicalValue(0, "kN"), new CanonicalValue(0, "kN"), new CanonicalValue(100, "kN"),
                    new CanonicalValue(0, "kN-m"), new CanonicalValue(0, "kN-m"), new CanonicalValue(0, "kN-m"),
                    new CanonicalValue(0, "m"), new CanonicalValue(0, "m"), new CanonicalValue(0, "m"))
            ];
        });

        var session = OpenFreshResultsSession();
        var service = new AnalysisResultsService(gateway, session);

        using var ctsA = new CancellationTokenSource();
        using var ctsB = new CancellationTokenSource();

        var taskA = service.GetBaseReactionsResultAsync(["DEAD"], null, ctsA.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var taskB = service.GetBaseReactionsResultAsync(["DEAD"], null, ctsB.Token);

        ctsA.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => taskA);
        Assert.False(observedToken.IsCancellationRequested);

        release.SetResult();
        var resultB = await taskB;
        Assert.Single(resultB.Rows);
        Assert.Equal(100, resultB.Rows[0].Fz.Value);
        Assert.Equal(1, gateway.BaseReactionCalls);
    }

    [Fact]
    public async Task AUD09_AnalysisResultsService_Cancelling_all_coalesced_callers_cancels_underlying_gateway()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var underlyingCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var gateway = new GatedResultsGateway(async ct =>
        {
            ct.Register(() => underlyingCancelled.TrySetResult());
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        });

        var session = OpenFreshResultsSession();
        var service = new AnalysisResultsService(gateway, session);

        using var ctsA = new CancellationTokenSource();
        using var ctsB = new CancellationTokenSource();

        var taskA = service.GetBaseReactionsResultAsync(["DEAD"], null, ctsA.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var taskB = service.GetBaseReactionsResultAsync(["DEAD"], null, ctsB.Token);

        ctsA.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => taskA);
        Assert.False(underlyingCancelled.Task.IsCompleted);

        ctsB.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => taskB);
        await underlyingCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AUD09_DesignResultsService_Cancelling_caller_A_does_not_cancel_coalesced_caller_B()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;

        var gateway = new GatedDesignGateway(async ct =>
        {
            observedToken = ct;
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return
            [
                new SteelDesignSummary(
                    "B1", "Beam", "W14X90", "OK", "ULS",
                    new CanonicalValue(0.75, "ratio"), new CanonicalValue(0.25, "ratio"),
                    new CanonicalValue(0.30, "ratio"), new CanonicalValue(0.20, "ratio"),
                    "ULS", new CanonicalValue(0.25, "ratio"),
                    "ULS", new CanonicalValue(0.10, "ratio"),
                    true)
            ];
        });

        var session = OpenFreshResultsSession();
        var service = new DesignResultsService(gateway, session);

        using var ctsA = new CancellationTokenSource();
        using var ctsB = new CancellationTokenSource();

        var taskA = service.GetSteelSummaryResultAsync("B1", ctsA.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var taskB = service.GetSteelSummaryResultAsync("B1", ctsB.Token);

        ctsA.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => taskA);
        Assert.False(observedToken.IsCancellationRequested);

        release.SetResult();
        var resultB = await taskB;
        Assert.Single(resultB.Rows);
        Assert.Equal("B1", resultB.Rows[0].FrameName);
        Assert.Equal(1, gateway.SteelCalls);
    }

    // =========================================================================
    // AUD-10: Pre-mutation ETABS enum & engineering parameter validation
    // =========================================================================

    [Fact]
    public async Task AUD10_Batch_rejects_invalid_material_shell_and_load_pattern_enums_before_any_mutation()
    {
        var session = ConnectedSession();
        var editor = new RecordingEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");
        var callsBeforeBatch = editor.Calls.Count;

        var invalidBatch = new[]
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5), // valid Phase 0
            BatchModelOperation.AddMaterial("M_BAD", "Unobtainium", 30_000_000, 0.2, 1e-5), // invalid material enum
            BatchModelOperation.AddMaterial("M_NUM", "999", 30_000_000, 0.2, 1e-5), // numeric enum rejected
            BatchModelOperation.AddSlabSection("S_BAD", "C30", 0.2, "PlateThin_DO_NOT_USE"), // deprecated shell enum rejected
            BatchModelOperation.AddWallSection("W_BAD", "C30", 0.25, "NotAShell"), // invalid shell enum
            BatchModelOperation.AddLoadPattern("LP_BAD", "NotAValidLoadPattern", 1.0), // invalid Phase 6 load pattern enum
            BatchModelOperation.AddLoadPattern("LP_NUM", "42", 0.0) // numeric load pattern enum rejected
        };

        var result = await service.ExecuteBatchAsync(invalidBatch);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(callsBeforeBatch, editor.Calls.Count);
        Assert.NotNull(result.ValidationErrors);
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 1 && e.Message.Contains("material type", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 2 && e.Message.Contains("material type", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 3 && e.Message.Contains("shell type", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 4 && e.Message.Contains("shell type", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 5 && e.Message.Contains("load pattern type", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 6 && e.Message.Contains("load pattern type", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AUD10_Batch_rejects_negative_self_weight_and_extra_load_flags_before_any_mutation()
    {
        var session = ConnectedSession();
        var editor = new RecordingEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");
        var callsBeforeBatch = editor.Calls.Count;

        var invalidBatch = new[]
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddLoadPattern("DEAD", "Dead", -1.0), // negative selfWeightMultiplier
            new BatchModelOperation("assign_point_load", Target: "P1", Ref: "DEAD", Values: [0, 0, -10, 0, 0, 0], Flags: [true, false])
        };

        var result = await service.ExecuteBatchAsync(invalidBatch);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(callsBeforeBatch, editor.Calls.Count);
        Assert.NotNull(result.ValidationErrors);
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 2 && e.Message.Contains("selfWeightMultiplier", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.ValidationErrors, e => e.StepIndex == 3 && e.Message.Contains("at most one optional flag", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AUD10_Single_item_editing_rejects_invalid_enums_before_calling_editor()
    {
        var session = ConnectedSession();
        var editor = new RecordingEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");
        var callsBefore = editor.Calls.Count;

        var ex1 = await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddMaterialAsync("M1", "BadMat", 30_000_000, 0.2, 1e-5));
        var ex2 = await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddSlabSectionAsync("S1", "M1", 0.2, "PlateThick_DO_NOT_USE"));
        var ex3 = await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddWallSectionAsync("W1", "M1", 0.2, "InvalidShell"));
        var ex4 = await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddLoadPatternAsync("LP1", "InvalidPattern", 1.0));

        Assert.Equal(ErrorCode.InvalidFilter, ex1.Code);
        Assert.Equal(ErrorCode.InvalidFilter, ex2.Code);
        Assert.Equal(ErrorCode.InvalidFilter, ex3.Code);
        Assert.Equal(ErrorCode.InvalidFilter, ex4.Code);
        Assert.Equal(callsBefore, editor.Calls.Count);
    }

    [Fact]
    public async Task AUD10_Batch_advances_model_revision_once_per_batch_not_per_step()
    {
        var session = ConnectedSession();
        var editor = new RecordingEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");
        Assert.Equal("r0", session.Snapshot.ModelRevision);

        var batch = new[]
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddFrameSection("B1", "C30", 0.5, 0.3),
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddPoint("P2", 4, 0, 0),
            BatchModelOperation.AddFrame("F1", "P1", "P2", "B1")
        };

        var result = await service.ExecuteBatchAsync(batch);

        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Equal(5, result.AppliedCount);
        Assert.Equal("r1", session.Snapshot.ModelRevision);
    }

    // =========================================================================
    // AUD-11: Eliminate N+1 COM requests in story-filtered load assignments
    // =========================================================================

    [Fact]
    public async Task AUD11_Story_filtered_load_assignments_uses_O1_batch_story_lookup_instead_of_N_plus_1_details()
    {
        var loadAssignments = Enumerable.Range(1, 50)
            .Select(i => new LoadAssignmentInfo(
                "frame",
                $"F{i}",
                "DEAD",
                "Distributed",
                "Global",
                10,
                new Dictionary<string, CanonicalValue> { ["value"] = new CanonicalValue(10.0, "kN/m") }))
            .ToArray();

        var storiesByObject = Enumerable.Range(1, 50)
            .ToDictionary(
                i => ("frame", $"F{i}"),
                i => (string?)(i <= 25 ? "Story1" : "Story2"));

        var targeted = new BulkLoadStoryReader(loadAssignments, storiesByObject);
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(new UnusedFullReader(), session, targeted, targeted, targeted, targeted);

        var page = await service.GetLoadAssignmentsPageAsync(null, 100, story: "Story1");

        Assert.Equal(25, page.Total);
        Assert.Equal(25, page.Items.Count);
        Assert.All(page.Items, item => Assert.True(int.Parse(item.ObjectName[1..]) <= 25));
        Assert.Equal(0, targeted.ObjectDetailsCalls);
        Assert.Equal(1, targeted.ObjectStoriesCalls);
    }

    [Fact]
    public async Task AUD11_Story_filtered_load_assignments_supports_wildcards_with_batch_story_lookup()
    {
        var loadAssignments = new[]
        {
            new LoadAssignmentInfo("frame", "F1", "DEAD", "Distributed", "Global", 10, new Dictionary<string, CanonicalValue>()),
            new LoadAssignmentInfo("frame", "F2", "DEAD", "Distributed", "Global", 10, new Dictionary<string, CanonicalValue>()),
            new LoadAssignmentInfo("area", "A1", "LIVE", "Uniform", "Global", 10, new Dictionary<string, CanonicalValue>())
        };
        var storiesByObject = new Dictionary<(string ObjectType, string Name), string?>
        {
            [("frame", "F1")] = "Story1",
            [("frame", "F2")] = "Roof",
            [("area", "A1")] = "Story2"
        };

        var targeted = new BulkLoadStoryReader(loadAssignments, storiesByObject);
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(new UnusedFullReader(), session, targeted, targeted, targeted, targeted);

        var page = await service.GetLoadAssignmentsPageAsync(null, 100, story: "Story*");

        Assert.Equal(2, page.Total);
        Assert.Equal(["A1", "F1"], page.Items.Select(x => x.ObjectName).OrderBy(x => x).ToArray());
        Assert.Equal(0, targeted.ObjectDetailsCalls);
        Assert.Equal(1, targeted.ObjectStoriesCalls);
    }

    // =========================================================================
    // AUD-14: Exact engineering identifiers in analysis readers & Helper lifecycle
    // =========================================================================

    [Fact]
    public void AUD14_All_ten_analysis_result_mappers_preserve_exact_identifiers_beyond_256_chars()
    {
        var longCase = "CASE_" + new string('A', 295);
        var longObject = "OBJ_" + new string('B', 296);
        var longElement = "ELM_" + new string('C', 296);
        var longPointElm = "PT_" + new string('D', 297);
        var longStory = "STORY_" + new string('E', 294);
        var longPier = "PIER_" + new string('F', 295);
        var longSpandrel = "SPANDREL_" + new string('G', 291);
        var longLabel = "LABEL_" + new string('H', 294);
        var longStepType = "STEP_" + new string('S', 300);

        Assert.Equal(300, longCase.Length);

        var baseReactions = EtabsGateway.MapBaseReactions(
            1, eForce.kN, eLength.m, [longCase], [longStepType], [1], [1], [2], [3], [4], [5], [6], 0, 0, 0);
        Assert.Equal(longCase, baseReactions[0].Case);
        Assert.Equal(256, baseReactions[0].StepType.Length);

        var jointDispl = EtabsGateway.MapJointDisplacements(
            1, eLength.m, [longObject], [longElement], [longCase], [longStepType], [1], [0.01], [0.02], [0.03], [0], [0], [0]);
        Assert.Equal(longObject, jointDispl[0].ObjectName);
        Assert.Equal(longElement, jointDispl[0].ElementName);
        Assert.Equal(longCase, jointDispl[0].Case);

        var jointReact = EtabsGateway.MapJointReactions(
            1, eForce.kN, eLength.m, [longObject], [longElement], [longCase], [longStepType], [1], [1], [2], [3], [4], [5], [6]);
        Assert.Equal(longObject, jointReact[0].ObjectName);
        Assert.Equal(longElement, jointReact[0].ElementName);
        Assert.Equal(longCase, jointReact[0].Case);

        var frameForces = EtabsGateway.MapFrameForces(
            1, eForce.kN, eLength.m, [longObject], [0], [longElement], [0], [longCase], [longStepType], [1], [1], [2], [3], [4], [5], [6]);
        Assert.Equal(longObject, frameForces[0].ObjectName);
        Assert.Equal(longElement, frameForces[0].ElementName);
        Assert.Equal(longCase, frameForces[0].Case);

        var areaForces = EtabsGateway.MapAreaForces(
            1, eForce.kN, eLength.m, [longObject], [longElement], [longPointElm], [longCase], [longStepType], [1],
            [1], [1], [1], [1], [1], [0], [1], [1], [1], [1], [1], [1], [0], [1], [1], [1], [0]);
        Assert.Equal(longObject, areaForces[0].ObjectName);
        Assert.Equal(longElement, areaForces[0].ElementName);
        Assert.Equal(longPointElm, areaForces[0].PointElementName);
        Assert.Equal(longCase, areaForces[0].Case);

        var shellStresses = EtabsGateway.MapShellStresses(
            1, eForce.kN, eLength.m, [longObject], [longElement], [longPointElm], [longCase], [longStepType], [1],
            [1], [1], [1], [1], [1], [0], [1], [1], [1], [1], [1], [1], [0], [1], [1], [1], [1], [0]);
        Assert.Equal(longObject, shellStresses[0].ObjectName);
        Assert.Equal(longElement, shellStresses[0].ElementName);
        Assert.Equal(longPointElm, shellStresses[0].PointElementName);
        Assert.Equal(longCase, shellStresses[0].Case);

        var pierForces = EtabsGateway.MapPierForces(
            1, eForce.kN, eLength.m, [longStory], [longPier], [longCase], ["Top"], [1], [2], [3], [4], [5], [6]);
        Assert.Equal(longStory, pierForces[0].Story);
        Assert.Equal(longPier, pierForces[0].Label);
        Assert.Equal(longCase, pierForces[0].Case);

        var spandrelForces = EtabsGateway.MapSpandrelForces(
            1, eForce.kN, eLength.m, [longStory], [longSpandrel], [longCase], ["Left"], [1], [2], [3], [4], [5], [6]);
        Assert.Equal(longStory, spandrelForces[0].Story);
        Assert.Equal(longSpandrel, spandrelForces[0].Label);
        Assert.Equal(longCase, spandrelForces[0].Case);

        var storyDrifts = EtabsGateway.MapStoryDrifts(
            1, eLength.m, [longStory], [longCase], [longStepType], [1], ["X"], [0.002], [longLabel], [0], [0], [3]);
        Assert.Equal(longStory, storyDrifts[0].Story);
        Assert.Equal(longCase, storyDrifts[0].Case);
        Assert.Equal(longLabel, storyDrifts[0].Label);

        var modal = EtabsGateway.MapModalParticipation(
            1, [longCase], [longStepType], [1], [0.5], [0.8], [0], [0], [0.8], [0], [0], [0], [0], [0], [0], [0], [0]);
        Assert.Equal(longCase, modal[0].Case);
    }

    [Fact]
    public void AUD14_ReleaseTemporaryComReference_handles_managed_Helper_null_and_IDisposable_safely()
    {
        // ETABSv1.Helper in ETABS 22.7 is a pure managed wrapper (Marshal.IsComObject == false).
        // Calling FinalReleaseComObject blindly would throw ArgumentException.
        var helper = new Helper();
        var exception = Record.Exception(() => EtabsGateway.ReleaseTemporaryComReference(helper));
        Assert.Null(exception);

        Assert.Null(Record.Exception(() => EtabsGateway.ReleaseTemporaryComReference(null)));

        var disposable = new TrackingDisposable();
        EtabsGateway.ReleaseTemporaryComReference(disposable);
        Assert.True(disposable.Disposed);
    }

    // =========================================================================
    // SEC-LOW-1: Sensitive Windows path redaction including paths with spaces
    // =========================================================================

    [Theory]
    [InlineData(
        @"Failed to open C:\Users\Sample Engineer User\Documents\model.edb because file is locked.",
        "Failed to open <redacted-path> because file is locked.",
        new[] { "Sample", "Engineer", "User", "model.edb" })]
    [InlineData(
        @"Could not load D:\Workspaces\Sample Project\Tower Model 1.edb.",
        "Could not load <redacted-path>.",
        new[] { "Workspaces", "Sample Project", "Tower Model 1.edb" })]
    [InlineData(
        @"Missing assembly 'C:\Program Files\Computers and Structures\ETABS 22\ETABSv1.dll'.",
        "Missing assembly '<redacted-path>'.",
        new[] { "Program Files", "Computers and Structures", "ETABSv1.dll" })]
    [InlineData(
        @"Cannot write ""C:\Users\O'Connor\My Projects\frame.edb"" to disk.",
        @"Cannot write ""<redacted-path>"" to disk.",
        new[] { "O'Connor", "My Projects", "frame.edb" })]
    [InlineData(
        @"Access denied to C:\Users\Sample Engineer User.",
        "Access denied to <redacted-path>.",
        new[] { "Sample", "Engineer", "User" })]
    [InlineData(
        @"Install directory C:\Program Files\Computers and Structures\ETABS 22",
        "Install directory <redacted-path>",
        new[] { "Program Files", "Computers and Structures", "ETABS 22" })]
    [InlineData(
        @"Could not copy C:\Users\Sample Engineer User\a.edb to D:\Workspaces\Sample Project\b.edb.",
        "Could not copy <redacted-path> to <redacted-path>.",
        new[] { "Sample", "Engineer", "User", "Workspaces", "a.edb", "b.edb" })]
    [InlineData(
        @"UNC share \\fileserver\Structural Models\Tower B\model.edb is offline.",
        "UNC share <redacted-path> is offline.",
        new[] { "fileserver", "Structural Models", "Tower B", "model.edb" })]
    [InlineData(
        @"Log path C:/Users/Sample Engineer User/AppData/Local/audit.jsonl failed.",
        "Log path <redacted-path> failed.",
        new[] { "Sample", "Engineer", "User", "audit.jsonl" })]
    public void SEC_LOW_1_SanitizeMessage_redacts_Windows_paths_containing_spaces(
        string input,
        string expected,
        string[] forbiddenFragments)
    {
        var sanitized = SafeErrorMessages.SanitizeMessage(input);

        Assert.Equal(expected, sanitized);
        foreach (var fragment in forbiddenFragments)
        {
            Assert.DoesNotContain(fragment, sanitized, StringComparison.OrdinalIgnoreCase);
        }
    }

    // =========================================================================
    // Test helpers & fakes
    // =========================================================================

    private static SessionStateMachine ConnectedSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        return session;
    }

    private static SessionStateMachine OpenSession(ConnectionOwnership ownership)
    {
        var session = new SessionStateMachine();
        session.Connect(ownership);
        session.OpenModel(@"C:\Models\building.edb");
        return session;
    }

    private static SessionStateMachine OpenFreshResultsSession()
    {
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        session.StartAnalysis();
        session.CompleteAnalysis();
        return session;
    }

    private sealed class TrackingDisposable : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class UnusedFullReader : IEtabsModelReader
    {
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Full snapshot should not be called.");
    }

    private sealed class GatedInspectionReader(Func<CancellationToken, Task<IReadOnlyList<StoryInfo>>> readStories)
        : IEtabsModelMetadataReader, IEtabsGeometryReader, IEtabsDefinitionsReader, IEtabsLoadAssignmentReader
    {
        public int StoriesCalls { get; private set; }

        public Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModelObjectCounts> ReadCountsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken ct = default)
        {
            StoriesCalls++;
            return readStories(ct);
        }
        public Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(string objectType, string name, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(IReadOnlyCollection<string> objectTypes, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadMaterialsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<FrameSectionInfo>> ReadFrameSectionsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadAreaSectionsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLinkPropertiesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<LoadPatternInfo>> ReadLoadPatternsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCasesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCombinationsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadGroupsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<DiaphragmInfo>> ReadDiaphragmsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadPierLabelsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadSpandrelLabelsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<LoadAssignmentInfo>> ReadLoadAssignmentsAsync(string? objectType, string? namePattern, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class BulkLoadStoryReader(
        IReadOnlyList<LoadAssignmentInfo> assignments,
        IReadOnlyDictionary<(string ObjectType, string Name), string?> storiesByObject)
        : IEtabsModelMetadataReader, IEtabsGeometryReader, IEtabsDefinitionsReader, IEtabsLoadAssignmentReader
    {
        public int ObjectDetailsCalls { get; private set; }
        public int ObjectStoriesCalls { get; private set; }

        public Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(string objectType, string name, CancellationToken ct = default)
        {
            ObjectDetailsCalls++;
            throw new InvalidOperationException("N+1 ReadObjectDetailsAsync must not be called for story-filtered load assignments.");
        }

        public Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(
            IReadOnlyCollection<string> objectTypes,
            CancellationToken ct = default)
        {
            ObjectStoriesCalls++;
            var filtered = storiesByObject
                .Where(kv => objectTypes.Contains(kv.Key.ObjectType, StringComparer.OrdinalIgnoreCase))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            return Task.FromResult<IReadOnlyDictionary<(string ObjectType, string Name), string?>>(filtered);
        }

        public Task<IReadOnlyList<LoadAssignmentInfo>> ReadLoadAssignmentsAsync(string? objectType, string? namePattern, CancellationToken ct = default) =>
            Task.FromResult(assignments);

        public Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModelObjectCounts> ReadCountsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadMaterialsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<FrameSectionInfo>> ReadFrameSectionsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadAreaSectionsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLinkPropertiesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<LoadPatternInfo>> ReadLoadPatternsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCasesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCombinationsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadGroupsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<DiaphragmInfo>> ReadDiaphragmsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadPierLabelsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<NamedTypeInfo>> ReadSpandrelLabelsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class GatedResultsGateway(Func<CancellationToken, Task<IReadOnlyList<BaseReactionResult>>> readBase) : IEtabsResultsGateway
    {
        public int BaseReactionCalls { get; private set; }

        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            BaseReactionCalls++;
            return readBase(cancellationToken);
        }

        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class GatedDesignGateway(Func<CancellationToken, Task<IReadOnlyList<SteelDesignSummary>>> readSteel) : IEtabsDesignGateway
    {
        public int SteelCalls { get; private set; }

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            SteelCalls++;
            return readSteel(cancellationToken);
        }
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class RecordingEditor : IEtabsModelEditor
    {
        public List<string> Calls { get; } = [];
        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) { Calls.Add($"create:{units}"); return Task.CompletedTask; }
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default) { Calls.Add($"material:{name}:{type}"); return Task.CompletedTask; }
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) { Calls.Add($"frame_section:{name}"); return Task.CompletedTask; }
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { Calls.Add($"slab:{name}:{shellType}"); return Task.CompletedTask; }
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { Calls.Add($"wall:{name}:{shellType}"); return Task.CompletedTask; }
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) { Calls.Add($"point:{name}"); return Task.FromResult(name); }
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) { Calls.Add($"frame:{name}"); return Task.FromResult(name); }
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) { Calls.Add($"area:{name}"); return Task.FromResult(name); }
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) { Calls.Add($"diaphragm:{name}"); return Task.CompletedTask; }
        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) { Calls.Add($"pier:{name}"); return Task.CompletedTask; }
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) { Calls.Add($"spandrel:{name}"); return Task.CompletedTask; }
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) { Calls.Add($"assign_diaphragm:{areaName}"); return Task.CompletedTask; }
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) { Calls.Add($"assign_pier:{areaName}"); return Task.CompletedTask; }
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) { Calls.Add($"assign_spandrel:{areaName}"); return Task.CompletedTask; }
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) { Calls.Add($"restraint:{pointName}"); return Task.CompletedTask; }
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) { Calls.Add($"load_pattern:{name}:{type}"); return Task.CompletedTask; }
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) { Calls.Add($"grid:{name}"); return Task.CompletedTask; }
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) { Calls.Add("stories"); return Task.CompletedTask; }
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) { Calls.Add($"load_case:{name}"); return Task.CompletedTask; }
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) { Calls.Add($"load_combo:{name}"); return Task.CompletedTask; }
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) { Calls.Add("mass_source"); return Task.CompletedTask; }
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) { Calls.Add($"point_load:{pointName}"); return Task.CompletedTask; }
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) { Calls.Add($"area_load:{areaName}"); return Task.CompletedTask; }
        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) { Calls.Add($"save:{path}"); return Task.CompletedTask; }
    }
}
