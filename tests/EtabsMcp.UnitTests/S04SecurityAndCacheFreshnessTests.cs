using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class S04SecurityAndCacheFreshnessTests
{
    [Fact]
    public async Task AUD13_Successful_heartbeat_does_not_clear_uncertain_mutation_state_or_unblock_mutations()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\tower.edb");
        session.MarkMutationUncertain();

        var gateway = new FakeLifecycleGateway { HeartbeatResult = true };
        var connections = new ConnectionService(gateway, session, new PathAllowlist([@"C:\Models"]));

        Assert.True(await connections.HeartbeatAsync());
        Assert.True(session.Snapshot.MutationStateUncertain);
        Assert.Equal("r0", session.Snapshot.ModelRevision);

        var editor = new ModelEditingService(new FakeModelEditor(), session, new PathAllowlist([@"C:\Models"]));
        var editError = await Assert.ThrowsAsync<EtabsMcpException>(() => editor.CreateModelAsync("kN-m-C"));
        Assert.Equal(ErrorCode.UncertainMutationState, editError.Code);

        var analysisResults = new AnalysisResultsService(new FakeResultsGateway(), session);
        var analysisReadError = await Assert.ThrowsAsync<EtabsMcpException>(() => analysisResults.GetBaseReactionsResultAsync(["DEAD"], null));
        Assert.Equal(ErrorCode.UncertainMutationState, analysisReadError.Code);

        var designResults = new DesignResultsService(new FakeDesignGateway(), session);
        var designReadError = await Assert.ThrowsAsync<EtabsMcpException>(() => designResults.GetSteelSummaryResultAsync("F1"));
        Assert.Equal(ErrorCode.UncertainMutationState, designReadError.Code);
    }

    [Fact]
    public async Task S04_D2_ExecuteBatch_preserves_UncertainMutationState_instead_of_FailedBeforeMutation()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        var editorGateway = new FakeModelEditor { ThrowUncertainOnAddMaterial = true };
        var service = new ModelEditingService(editorGateway, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.ExecuteBatchAsync([
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5)
        ]));

        Assert.Equal(ErrorCode.UncertainMutationState, error.Code);
        Assert.Contains("indeterminate", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task S04_D3_AUD05_ChangeSet_Apply_advances_revision_on_partial_failure_and_preserves_UncertainMutationState()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"s04-cs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modelPath = Path.Combine(tempDir, "model.edb");
            await File.WriteAllTextAsync(modelPath, "stub-edb");

            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            session.OpenModel(modelPath);
            session.StartAnalysis();
            session.CompleteAnalysis();
            Assert.True(session.Snapshot.ResultsFresh);

            var changeGateway = new FakeChangeGateway
            {
                FailFrame = "F2",
                FailWithUncertain = false
            };
            var approvalGate = new InMemoryHumanApprovalGate();
            var tokens = new ConfirmationTokenStore(approvalGate: approvalGate);
            var service = new ChangeSetService(changeGateway, new FakeLifecycleGateway(), session, new PathAllowlist([tempDir]), tokens);

            var preview = await service.PreviewAsync("cs-partial", "r0", [
                new ChangeSetOperation("modify_frame_section_assignment", "op1", "F1", Section: "W18X35"),
                new ChangeSetOperation("modify_frame_section_assignment", "op2", "F2", Section: "W18X35")
            ]);
            approvalGate.Approve(preview.ConfirmationToken);

            var partialError = await Assert.ThrowsAsync<EtabsMcpException>(() => service.ApplyAsync("cs-partial", preview.ConfirmationToken));
            Assert.Equal(ErrorCode.PartialMutation, partialError.Code);
            // AUD-05: op1 already mutated the model, so revision must advance and ResultsFresh must become false.
            Assert.Equal("r1", session.Snapshot.ModelRevision);
            Assert.False(session.Snapshot.ResultsFresh);

            // Now verify UncertainMutationState is preserved and NOT wrapped into PartialMutation.
            changeGateway.FailFrame = "F2";
            changeGateway.FailWithUncertain = true;
            var preview2 = await service.PreviewAsync("cs-uncertain", "r1", [
                new ChangeSetOperation("modify_frame_section_assignment", "op1", "F1", Section: "W18X35"),
                new ChangeSetOperation("modify_frame_section_assignment", "op2", "F2", Section: "W18X35")
            ]);
            approvalGate.Approve(preview2.ConfirmationToken);

            var uncertainError = await Assert.ThrowsAsync<EtabsMcpException>(() => service.ApplyAsync("cs-uncertain", preview2.ConfirmationToken));
            Assert.Equal(ErrorCode.UncertainMutationState, uncertainError.Code);
            Assert.Contains("indeterminate", uncertainError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("r2", session.Snapshot.ModelRevision);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task S04_D3_ChangeSet_Apply_rejects_model_locked_after_preview_without_mutating()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"s04-lock-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modelPath = Path.Combine(tempDir, "model.edb");
            await File.WriteAllTextAsync(modelPath, "stub-edb");

            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            session.OpenModel(modelPath);

            var changeGateway = new FakeChangeGateway { IsLocked = false };
            var service = new ChangeSetService(changeGateway, new FakeLifecycleGateway(), session, new PathAllowlist([tempDir]), new ConfirmationTokenStore());

            var preview = await service.PreviewAsync("cs-lock", "r0", [
                new ChangeSetOperation("modify_frame_section_assignment", "op1", "F1", Section: "W18X35")
            ]);
            Assert.Contains("do not replace human authorization", preview.ApprovalRequiredNote, StringComparison.OrdinalIgnoreCase);

            // Simulate external GUI locking the model between Preview and Apply.
            changeGateway.IsLocked = true;
            var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.ApplyAsync("cs-lock", preview.ConfirmationToken));
            Assert.Equal(ErrorCode.ModelLocked, error.Code);
            Assert.Equal(0, changeGateway.SetFrameSectionCalls);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void S04_D5_InMemoryResultStore_evicts_superseded_handle_when_fresh_rows_differ_under_same_binding()
    {
        var store = new InMemoryResultStore();
        var binding = new ResultBinding("model-1", "r0", ResultFamily.BaseReactions, 1);

        var first = store.Store(binding, "base:DEAD", [CreateBaseReaction(-100)]);
        // External GUI edit + re-run produces -200 kN under the same internal binding/revision!
        var second = store.Store(binding, "base:DEAD", [CreateBaseReaction(-200)]);

        Assert.NotEqual(first.ResultId, second.ResultId);
        Assert.Equal(-200, second.Rows[0].Fz.Value);

        // Old historical handle must be evicted and never served as current!
        var error = Assert.Throws<EtabsMcpException>(() => store.GetById<BaseReactionResult>(first.ResultId, ResultFamily.BaseReactions, binding));
        Assert.Equal(ErrorCode.ResultNotFound, error.Code);
    }

    [Theory]
    [InlineData(ConnectionOwnership.Attached)]
    [InlineData(ConnectionOwnership.StartedByServer)]
    public async Task AUD17_Both_Attached_and_StartedByServer_reflect_count_preserving_external_GUI_edits_and_invalidate_cursors(ConnectionOwnership ownership)
    {
        var session = new SessionStateMachine();
        session.Connect(ownership);
        session.OpenModel(@"C:\Models\frame.edb");

        var reader = new MutableTargetedReader();
        using var service = new ModelInspectionService(reader, session, reader, reader, reader, reader);

        // Initial page 1 of 2 frames (limit=1 -> produces NextCursor).
        var page1 = await service.GetFramesPageAsync(null, 1);
        Assert.Single(page1.Items);
        Assert.Equal("W14X22", page1.Items[0].Section);
        Assert.NotNull(page1.NextCursor);

        var prefsBefore = await service.GetDesignPreferencesAsync();
        Assert.Equal("AISC 360-16", prefsBefore.SteelCode);

        var fileBefore = await service.GetFileInfoAsync();
        Assert.False(fileBefore.IsLocked);

        // Simulate count-preserving external GUI edits WITHOUT touching session.ModelRevision!
        reader.Frames = [
            reader.Frames[0] with { Section = "W18X35" },
            reader.Frames[1]
        ];
        reader.DesignPreferences = reader.DesignPreferences with { SteelCode = "AISC 360-22" };
        reader.FileInfo = reader.FileInfo with { IsLocked = true };

        // 1. Fresh inspection reads immediately see the new section, design code, and lock state!
        var freshFrames = await service.GetFramesPageAsync(null, 10);
        Assert.Equal("W18X35", freshFrames.Items[0].Section);
        Assert.Equal("AISC 360-22", (await service.GetDesignPreferencesAsync()).SteelCode);
        Assert.True((await service.GetFileInfoAsync()).IsLocked);

        // 2. Stale pagination cursor from before the count-preserving edit MUST fail instead of silently mixing pages!
        var cursorError = await Assert.ThrowsAsync<EtabsMcpException>(() => service.GetFramesPageAsync(page1.NextCursor, 1));
        Assert.Equal(ErrorCode.InvalidCursor, cursorError.Code);
    }

    private static BaseReactionResult CreateBaseReaction(double fz) => new(
        "DEAD", "Static", 0,
        new(0, "kN"), new(0, "kN"), new(fz, "kN"),
        new(0, "kN-m"), new(0, "kN-m"), new(0, "kN-m"),
        new(0, "m"), new(0, "m"), new(0, "m"));

    private static SteelDesignSummary CreateSteelSummary(string frame, double ratio) => new(
        frame, "Column", "W14X90", "OK", "COMBO1",
        new(ratio, "ratio"), new(0.2, "ratio"), new(0.3, "ratio"), new(0.1, "ratio"),
        "COMBO1", new(0.1, "ratio"), "COMBO1", new(0.1, "ratio"), true);

    private sealed class FakeLifecycleGateway : IEtabsGateway
    {
        public bool HeartbeatResult { get; set; } = true;
        public Task<EtabsConnectionInfo> StartAsync(CancellationToken ct = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<EtabsConnectionInfo> AttachAsync(CancellationToken ct = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<bool> HeartbeatAsync(CancellationToken ct = default) => Task.FromResult(HeartbeatResult);
        public Task OpenModelAsync(string path, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CloseAsync(bool save, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeModelEditor : IEtabsModelEditor
    {
        public bool ThrowUncertainOnAddMaterial { get; set; }
        public Task CreateModelAsync(string units, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken ct = default)
            => ThrowUncertainOnAddMaterial
                ? throw new EtabsMcpException(ErrorCode.UncertainMutationState, "Timed out inside COM.")
                : Task.CompletedTask;
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken ct = default) => Task.FromResult(name);
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken ct = default) => Task.FromResult(name);
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken ct = default) => Task.FromResult(name);
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddPierLabelAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveAsAsync(string path, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeChangeGateway : IEtabsChangeGateway
    {
        private readonly Dictionary<string, string> sections = new(StringComparer.Ordinal) { ["F1"] = "W14X22", ["F2"] = "W14X22" };
        public bool IsLocked { get; set; }
        public string? FailFrame { get; set; }
        public bool FailWithUncertain { get; set; }
        public int SetFrameSectionCalls { get; private set; }

        public Task<bool> IsModelLockedAsync(CancellationToken ct = default) => Task.FromResult(IsLocked);
        public Task<string?> GetFrameSectionAsync(string frameName, CancellationToken ct = default) => Task.FromResult(sections.TryGetValue(frameName, out var s) ? s : null);
        public Task<bool> FrameSectionExistsAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(true);
        public Task SetFrameSectionAsync(string frameName, string sectionName, CancellationToken ct = default)
        {
            SetFrameSectionCalls++;
            if (string.Equals(frameName, FailFrame, StringComparison.Ordinal))
            {
                if (FailWithUncertain) throw new EtabsMcpException(ErrorCode.UncertainMutationState, "Timed out inside COM.");
                throw new InvalidOperationException("COM error 1");
            }

            sections[frameName] = sectionName;
            return Task.CompletedTask;
        }
        public Task<bool[]?> GetPointRestraintAsync(string pointName, CancellationToken ct = default) => Task.FromResult<bool[]?>(null);
        public Task SetPointRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken ct = default) => Task.CompletedTask;
        public Task<FrameReleaseState?> GetFrameReleasesAsync(string frameName, CancellationToken ct = default) => Task.FromResult<FrameReleaseState?>(null);
        public Task SetFrameReleasesAsync(string frameName, IReadOnlyList<bool> start, IReadOnlyList<bool> end, IReadOnlyList<double> partialStart, IReadOnlyList<double> partialEnd, CancellationToken ct = default) => Task.CompletedTask;
        public Task<FrameEndOffsetState?> GetFrameEndOffsetAsync(string frameName, CancellationToken ct = default) => Task.FromResult<FrameEndOffsetState?>(null);
        public Task SetFrameEndOffsetAsync(string frameName, FrameEndOffsetState value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<StaticLoadCaseState?> GetStaticLoadCaseAsync(string caseName, CancellationToken ct = default) => Task.FromResult<StaticLoadCaseState?>(null);
        public Task<bool> LoadPatternExistsAsync(string patternName, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetStaticLoadCaseAsync(string caseName, StaticLoadCaseState value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ResponseComboState?> GetResponseComboAsync(string comboName, CancellationToken ct = default) => Task.FromResult<ResponseComboState?>(null);
        public Task<bool> LinearStaticLoadCaseExistsAsync(string caseName, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetResponseComboAsync(string comboName, ResponseComboState value, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteFrameAsync(string frameName, CancellationToken ct = default) => Task.CompletedTask;
        public Task RenameFrameAsync(string frameName, string newName, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveCurrentAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveAsChangeAsync(string path, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeResultsGateway : IEtabsResultsGateway
    {
        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BaseReactionResult>>([CreateBaseReaction(-100)]);
        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string p, IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<JointDisplacementResult>>([]);
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string p, IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<JointReactionResult>>([]);
        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string f, IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FrameForceResult>>([]);
        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string a, IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AreaForceResult>>([]);
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string a, IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ShellStressResult>>([]);
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PierForceResult>>([]);
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SpandrelForceResult>>([]);
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoryDriftResult>>([]);
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> c, IReadOnlyList<string> cb, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ModalParticipationResult>>([]);
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SteelDesignSummary>>([CreateSteelSummary(frameName, 0.5)]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }

    private sealed class FakeMetadataProbeReader : IEtabsModelMetadataReader
    {
        public ModelLightProbe Probe { get; set; } = new(@"C:\Models\tower.edb", true, 1024, DateTimeOffset.UtcNow, new(1, 2, 1, 0));
        public Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken ct = default) => Task.FromResult(Probe);
        public Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken ct = default) => Task.FromResult(new ModelFileInfo(Probe.ModelPath ?? "", Probe.IsLocked, Probe.FileSizeBytes, Probe.LastWriteTimeUtc));
        public Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken ct = default) => Task.FromResult(new PresentUnitSystem("kN", "m", "C"));
        public Task<ModelObjectCounts> ReadCountsAsync(CancellationToken ct = default) => Task.FromResult(Probe.Counts);
        public Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoryInfo>>([]);
        public Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken ct = default) => Task.FromResult(new MassSourceInfo(true, false, false, []));
        public Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken ct = default) => Task.FromResult(new DesignPreferencesInfo("ACI 318-19", "AISC 360-22", "", ""));
    }

    private sealed class MutableTargetedReader : IEtabsModelReader, IEtabsModelMetadataReader, IEtabsGeometryReader, IEtabsDefinitionsReader, IEtabsLoadAssignmentReader
    {
        public ModelFileInfo FileInfo { get; set; } = new(@"C:\Models\frame.edb", false, 1024, DateTimeOffset.UtcNow);
        public DesignPreferencesInfo DesignPreferences { get; set; } = new("ACI 318-19", "AISC 360-16", "", "");
        public FrameInfo[] Frames { get; set; } = [
            new FrameInfo("F1", "P1", "P2", "W14X22", null),
            new FrameInfo("F2", "P2", "P3", "W14X22", null)
        ];

        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken ct = default) => throw new InvalidOperationException("Full snapshot must not be called.");
        public Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken ct = default) => Task.FromResult(new ModelLightProbe(FileInfo.Path, FileInfo.IsLocked, FileInfo.SizeBytes, FileInfo.LastModifiedUtc, new(1, 3, Frames.Length, 0)));
        public Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken ct = default) => Task.FromResult(FileInfo);
        public Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken ct = default) => Task.FromResult(new PresentUnitSystem("kN", "m", "C"));
        public Task<ModelObjectCounts> ReadCountsAsync(CancellationToken ct = default) => Task.FromResult(new ModelObjectCounts(1, 3, Frames.Length, 0));
        public Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoryInfo>>([]);
        public Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken ct = default) => Task.FromResult(new MassSourceInfo(true, false, false, []));
        public Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken ct = default) => Task.FromResult(DesignPreferences);
        public Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(CancellationToken ct = default)
            => Task.FromResult<(IReadOnlyList<PointInfo>, IReadOnlyList<PointRestraintInfo>)>(([], []));
        public Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FrameInfo>>(Frames);
        public Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AreaInfo>>([]);
        public Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LinkInfo>>([]);
        public Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GridSystemInfo>>([]);
        public Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(string objectType, string name, CancellationToken ct = default) => Task.FromResult<ObjectDetailsInfo?>(null);
        public Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(IReadOnlyCollection<string> objectTypes, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<(string ObjectType, string Name), string?>>(new Dictionary<(string ObjectType, string Name), string?>());
        public Task<IReadOnlyList<NamedTypeInfo>> ReadMaterialsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<FrameSectionInfo>> ReadFrameSectionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FrameSectionInfo>>([]);
        public Task<IReadOnlyList<NamedTypeInfo>> ReadAreaSectionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLinkPropertiesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<LoadPatternInfo>> ReadLoadPatternsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LoadPatternInfo>>([]);
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCasesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCombinationsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<NamedTypeInfo>> ReadGroupsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<DiaphragmInfo>> ReadDiaphragmsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DiaphragmInfo>>([]);
        public Task<IReadOnlyList<NamedTypeInfo>> ReadPierLabelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<NamedTypeInfo>> ReadSpandrelLabelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NamedTypeInfo>>([]);
        public Task<IReadOnlyList<LoadAssignmentInfo>> ReadLoadAssignmentsAsync(string? objectType, string? namePattern, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LoadAssignmentInfo>>([]);
    }
}
