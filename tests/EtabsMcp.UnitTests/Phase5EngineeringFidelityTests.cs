using System.Text.Json;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Gateway;
using ETABSv1;

namespace EtabsMcp.UnitTests;

public sealed class Phase5EngineeringFidelityTests
{
    // =========================================================================
    // Wave B: Concrete Design Code Schema & Validation (GAP-25)
    // =========================================================================

    [Fact]
    public void ConcreteDesignCodeSchema_resolves_semantic_keys_and_rejects_unknown_keys()
    {
        Assert.Equal(5, ConcreteDesignCodeSchema.ResolvePreferenceItem("seismic_design_category", null));
        Assert.Equal(8, ConcreteDesignCodeSchema.ResolvePreferenceItem("design-system-sds", null));
        Assert.Equal(18, ConcreteDesignCodeSchema.ResolvePreferenceItem("multi_response_case_design", null));
        Assert.Equal(1, ConcreteDesignCodeSchema.ResolveOverwriteItem("framing_type", null));
        Assert.Equal(3, ConcreteDesignCodeSchema.ResolveOverwriteItem("unbraced_length_ratio_major", null));
        Assert.Equal(13, ConcreteDesignCodeSchema.ResolveOverwriteItem("consider_min_eccentricity", null));

        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ResolvePreferenceItem("unknown_pref", null));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ResolveOverwriteItem("unknown_overwrite", null));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ResolvePreferenceItem(null, 0));
    }

    [Fact]
    public void ConcreteDesignCodeSchema_validates_aci318_19_preferences_and_quirk01_item9()
    {
        ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 1, 24);
        ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 2, 11);
        ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 5, 4);
        ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 8, 0.32);
        ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 10, 0.90);
        ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 18, 5);

        // QUIRK-01: ACI 318-19 Item 9 is unsupported on ETABS 22.7, whereas ACI 318-14 allows 1 or 2
        var ex = Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 9, 1));
        Assert.Contains(DesignCapabilityStatus.NativeOapiUnsupported, ex.Message);
        ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_14", 9, 2);

        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 1, 6));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 2, 10));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 5, 7));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 8, -0.1));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 10, 0));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 18, 6));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidatePreferenceValue("ACI318_19", 19, 1));
    }

    [Fact]
    public void ConcreteDesignCodeSchema_validates_overwrites_and_item13_reset_refusal()
    {
        ConcreteDesignCodeSchema.ValidateOverwriteValue("ACI318_19", 1, 2);
        ConcreteDesignCodeSchema.ValidateOverwriteValue("ACI318_19", 3, 0.85);
        ConcreteDesignCodeSchema.ValidateOverwriteValue("ACI318_19", 13, 1);

        Assert.Equal(0.0, ConcreteDesignCodeSchema.RequireOverwriteResetValue("ACI318_19", 1));
        Assert.Equal(0.0, ConcreteDesignCodeSchema.RequireOverwriteResetValue("ACI318_19", 12));
        var resetEx = Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.RequireOverwriteResetValue("ACI318_19", 13));
        Assert.Contains(DesignCapabilityStatus.NativeOapiUnsupported, resetEx.Message);

        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidateOverwriteValue("ACI318_19", 1, 5));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidateOverwriteValue("ACI318_19", 3, -0.5));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidateOverwriteValue("ACI318_19", 13, 2));
        Assert.Throws<EtabsMcpException>(() => ConcreteDesignCodeSchema.ValidateOverwriteValue("ACI318_19", 14, 1));
    }

    // =========================================================================
    // Wave C: Slab/Mat Validation & Load Case Safety (GAP-26)
    // =========================================================================

    [Fact]
    public void SlabType_parsing_allows_mat_and_footing_and_rejects_stiff_do_not_use()
    {
        Assert.Equal(eSlabType.Slab, EtabsGateway.ParseAllowedSlabType("Slab"));
        Assert.Equal(eSlabType.Mat, EtabsGateway.ParseAllowedSlabType("Mat"));
        Assert.Equal(eSlabType.Footing, EtabsGateway.ParseAllowedSlabType("Footing"));
        Assert.Equal(eSlabType.Drop, EtabsGateway.ParseAllowedSlabType("Drop"));
        Assert.Equal(eSlabType.Ribbed, EtabsGateway.ParseAllowedSlabType("Ribbed"));
        Assert.Equal(eSlabType.Waffle, EtabsGateway.ParseAllowedSlabType("Waffle"));
        Assert.Equal(eSlabType.Slab, EtabsGateway.ParseAllowedSlabType(null));

        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ParseAllowedSlabType("Stiff_DO_NOT_USE"));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ParseAllowedSlabType("5"));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ParseAllowedSlabType("InvalidSlab"));
    }

    [Fact]
    public void LoadCaseDeletion_candidate_validation_blocks_system_cases()
    {
        EtabsGateway.ValidateLoadCaseDeletionCandidate("TORS_X");
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateLoadCaseDeletionCandidate("~LLRF"));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateLoadCaseDeletionCandidate(""));
    }

    // =========================================================================
    // Wave D: Grid Lines (GAP-15) & Groups (GAP-18) Pure Helpers
    // =========================================================================

    [Fact]
    public void GridLines_merge_converts_units_and_preserves_other_systems()
    {
        string[] fields = ["Name", "LineType", "ID", "Ordinate", "Angle", "X1", "Y1", "X2", "Y2", "BubbleLoc", "Visible"];
        string[] existing =
        [
            "G1", "X (Cartesian)", "OLD_A", "1000", "", "", "", "", "", "End", "Yes",
            "G2", "X (Cartesian)", "OTHER_A", "2000", "", "", "", "", "", "End", "Yes"
        ];

        var req = new SetGridLinesRequest(
            "G1",
            [
                new GridLineAuthoringEntry("X", "A", OrdinateMeters: 0.0, BubbleLocation: "End", Visible: true),
                new GridLineAuthoringEntry("X (Cartesian)", "B", OrdinateMeters: 6.0, BubbleLocation: "End", Visible: true),
                new GridLineAuthoringEntry("Y", "1", OrdinateMeters: 5.0, BubbleLocation: "Start", Visible: true)
            ],
            ReplaceExistingForSystem: true);

        EtabsGateway.ValidateGridLinesRequest(req);
        var rows = EtabsGateway.BuildMergedGridLineRows(req, fields, 2, existing, m => m * 1000.0);

        Assert.Equal(4, rows.Count);
        Assert.Equal("G2", rows[0][0]);
        Assert.Equal("G1", rows[1][0]);
        Assert.Equal("X (Cartesian)", rows[1][1]);
        Assert.Equal("A", rows[1][2]);
        Assert.Equal("0", rows[1][3]);
        Assert.Equal("6000", rows[2][3]);
        Assert.Equal("Y (Cartesian)", rows[3][1]);
        Assert.Equal("5000", rows[3][3]);
    }

    [Fact]
    public void GridLines_validation_rejects_bad_types_bubbles_and_missing_coords()
    {
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGridLinesRequest(new SetGridLinesRequest("G1", [])));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGridLinesRequest(new SetGridLinesRequest("G1",
            [new GridLineAuthoringEntry("Radial", "A", OrdinateMeters: 0)])));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGridLinesRequest(new SetGridLinesRequest("G1",
            [new GridLineAuthoringEntry("X", "A", OrdinateMeters: 0, BubbleLocation: "Middle")])));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGridLinesRequest(new SetGridLinesRequest("G1",
            [new GridLineAuthoringEntry("General", "G1", X1Meters: 0, Y1Meters: 0)])));
    }

    [Fact]
    public void GroupMembership_validation_and_type_mapping_behave_deterministically()
    {
        Assert.Equal("Point", EtabsGateway.MapGroupObjectType(1));
        Assert.Equal("Frame", EtabsGateway.MapGroupObjectType(2));
        Assert.Equal("Area", EtabsGateway.MapGroupObjectType(5));
        Assert.Equal("Link", EtabsGateway.MapGroupObjectType(7));

        EtabsGateway.ValidateGroupMembershipRequest(new GroupMembershipRequest("IMF_FRAMES", "Frame", ["F1", "F2"]));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGroupMembershipRequest(new GroupMembershipRequest("G", "Solid", ["S1"])));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.ValidateGroupMembershipRequest(new GroupMembershipRequest("G", "Frame", [])));
    }

    // =========================================================================
    // Batch Orchestration & Inspection
    // =========================================================================

    [Fact]
    public async Task CreateModelBatch_executes_phase5_ops_in_strict_dependency_order()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        var fake = new Phase5FakeGateway();
        var service = new ModelEditingService(
            fake,
            session,
            new PathAllowlist([@"C:\Models"]),
            loadingAnalysisGateway: fake,
            concreteDesignGateway: fake,
            phase5ModelingGateway: fake);
        await service.CreateModelAsync("kN-m-C");

        var matConfig = JsonDocument.Parse("{\"slabType\":\"Mat\"}").RootElement;
        var gridConfig = JsonDocument.Parse("{\"lines\":[{\"lineType\":\"X\",\"id\":\"A\",\"ordinateMeters\":0},{\"lineType\":\"Y\",\"id\":\"1\",\"ordinateMeters\":0}]}").RootElement;
        var cleanupConfig = JsonDocument.Parse("{\"dryRun\":true}").RootElement;

        var result = await service.ExecuteBatchAsync(
        [
            new BatchModelOperation("cleanup_unused_definitions", Config: cleanupConfig),
            new BatchModelOperation("delete_load_case", Target: "EXTRA_CASE"),
            new BatchModelOperation("reset_concrete_design_overwrite", Target: "F1", Ref: "framing_type"),
            new BatchModelOperation("set_concrete_design_overwrite", Type: "group", Target: "IMF_FRAMES", Ref: "framing_type", Values: [2]),
            new BatchModelOperation("set_concrete_design_preference", Ref: "design_system_sds", Values: [0.32]),
            new BatchModelOperation("set_design_code", Type: "Concrete", Ref: "ACI 318-19"),
            new BatchModelOperation("add_load_pattern", Name: "TORS_X", Type: "Quake", Values: [0], Flags: [false]),
            new BatchModelOperation("assign_group", Type: "Frame", Ref: "IMF_FRAMES", Names: ["F1"]),
            new BatchModelOperation("add_group", Name: "IMF_FRAMES"),
            new BatchModelOperation("set_grid_lines", Target: "G1", Config: gridConfig),
            BatchModelOperation.AddGridSystem("G1", 0, 0, 0),
            BatchModelOperation.AddFrame("F1", "P1", "P2", "B300x500"),
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddPoint("P2", 6, 0, 0),
            new BatchModelOperation("add_slab_section", Name: "RAFT700", Type: "ShellThick", Ref: "C30", Values: [0.7], Config: matConfig),
            BatchModelOperation.AddFrameSection("B300x500", "C30", 0.5, 0.3),
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5)
        ]);

        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Equal(17, result.AppliedCount);

        var log = fake.CallLog;
        Assert.True(log.IndexOf("add_group:IMF_FRAMES") < log.IndexOf("assign_group:IMF_FRAMES"));
        Assert.True(log.IndexOf("add_grid:G1") < log.IndexOf("set_grid_lines:G1"));
        Assert.True(log.IndexOf("add_frame:F1") < log.IndexOf("assign_group:IMF_FRAMES"));
        Assert.True(log.IndexOf("set_design_code:Concrete:ACI 318-19") < log.IndexOf("set_pref:8=0.32"));
        Assert.True(log.IndexOf("set_design_code:Concrete:ACI 318-19") < log.IndexOf("set_overwrite_group:IMF_FRAMES:1=2"));
        Assert.True(log.IndexOf("set_overwrite_group:IMF_FRAMES:1=2") < log.IndexOf("cleanup:dry=True"));
        Assert.Contains("add_slab:RAFT700:Mat", log);
        Assert.Contains("add_pattern:TORS_X:addCase=False", log);
        Assert.Contains("delete_case:EXTRA_CASE", log);
        Assert.Contains("reset_overwrite:F1:1", log);
    }

    [Fact]
    public async Task CreateModelBatch_rejects_system_load_case_deletion_and_All_group_deletion_before_mutation()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        var fake = new Phase5FakeGateway();
        var service = new ModelEditingService(fake, session, new PathAllowlist([@"C:\Models"]),
            loadingAnalysisGateway: fake, concreteDesignGateway: fake, phase5ModelingGateway: fake);
        await service.CreateModelAsync("kN-m-C");

        var result = await service.ExecuteBatchAsync(
        [
            new BatchModelOperation("delete_load_case", Target: "~LLRF"),
            new BatchModelOperation("delete_group", Target: "All")
        ]);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(0, result.AppliedCount);
        Assert.Empty(fake.CallLog);
        Assert.NotNull(result.ValidationErrors);
        Assert.Equal(2, result.ValidationErrors!.Count);
    }

    [Fact]
    public async Task CreateModelBatch_tracks_auto_load_case_only_when_addAnalysisCase_is_true()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        var fake = new Phase5FakeGateway();
        var service = new ModelEditingService(fake, session, new PathAllowlist([@"C:\Models"]),
            loadingAnalysisGateway: fake, concreteDesignGateway: fake, phase5ModelingGateway: fake);
        await service.CreateModelAsync("kN-m-C");

        // Same batch: add_load_pattern with default addAnalysisCase=true -> usable in add_load_combo
        var sameBatch = await service.ExecuteBatchAsync(
        [
            new BatchModelOperation("add_load_pattern", Name: "REF_CASE", Type: "Other", Values: [0.0]),
            BatchModelOperation.AddLoadCombo("COMBO_SAME", 0, ["REF_CASE"], [1.0])
        ]);
        Assert.Equal(BatchExecutionStatus.Complete, sameBatch.Status);
        Assert.Equal(2, sameBatch.AppliedCount);

        // Next batch: REF_CASE must remain in knownLoadCases
        var nextBatch = await service.ExecuteBatchAsync(
        [
            BatchModelOperation.AddLoadCombo("COMBO_NEXT", 0, ["REF_CASE"], [1.2])
        ]);
        Assert.Equal(BatchExecutionStatus.Complete, nextBatch.Status);

        // Suppressed auto analysis case (addAnalysisCase=false) must be REJECTED by add_load_combo
        var suppressedBatch = await service.ExecuteBatchAsync(
        [
            new BatchModelOperation("add_load_pattern", Name: "NO_CASE_PAT", Type: "Quake", Values: [0.0], Flags: [false]),
            BatchModelOperation.AddLoadCombo("COMBO_BAD", 0, ["NO_CASE_PAT"], [1.0])
        ]);
        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, suppressedBatch.Status);
        Assert.Contains(suppressedBatch.ValidationErrors!, e => e.Message.Contains("NO_CASE_PAT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModelInspectionService_reads_phase5_preferences_overwrites_combos_and_groups()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\phase5.edb");

        var fake = new Phase5FakeGateway();
        var inspections = new ModelInspectionService(
            fake,
            session,
            concreteDesignGateway: fake,
            phase5ModelingGateway: fake);

        var prefs = await inspections.GetConcreteDesignPreferencesReportAsync();
        Assert.Equal("ACI 318-19", prefs.CodeName);
        Assert.Single(prefs.Items);
        Assert.Equal(0.32, prefs.Items[0].Value);

        var overwrites = await inspections.GetConcreteDesignOverwritesPageAsync(null, 10);
        Assert.Single(overwrites.Items);
        Assert.Equal(ConcreteDesignCodeSchema.SourceUserOverwrite, overwrites.Items[0].Items[0].Source);
        Assert.Equal("Sway Intermediate", overwrites.Items[0].Items[0].DisplayValue);

        var combos = await inspections.GetDesignStrengthCombosAsync();
        Assert.Equal(3, combos.Count);

        var groups = await inspections.GetGroupMembershipsPageAsync(null, 10);
        Assert.Single(groups.Items);
        Assert.Equal("IMF_FRAMES", groups.Items[0].Name);
        Assert.Single(groups.Items[0].Members);
    }

    // =========================================================================
    // Minimal In-Memory Fake for Phase V Unit Tests
    // =========================================================================

    private sealed class Phase5FakeGateway :
        IEtabsModelEditor,
        IEtabsModelReader,
        IEtabsGeometryReader,
        IEtabsLoadingAnalysisGateway,
        IEtabsConcreteDesignGateway,
        IEtabsPhase5ModelingGateway
    {
        public List<string> CallLog { get; } = [];

        public Task CreateModelAsync(string units, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double e, double nu, double a, CancellationToken ct = default) { CallLog.Add($"add_mat:{name}"); return Task.CompletedTask; }
        public Task AddRectangularFrameSectionAsync(string name, string mat, double d, double w, CancellationToken ct = default) { CallLog.Add($"add_fsec:{name}"); return Task.CompletedTask; }
        public Task AddSlabSectionAsync(string name, string mat, double t, string shellType, CancellationToken ct = default) => AddSlabSectionAsync(name, mat, t, shellType, "Slab", ct);
        public Task AddSlabSectionAsync(string name, string mat, double t, string shellType, string slabType, CancellationToken ct = default) { CallLog.Add($"add_slab:{name}:{slabType}"); return Task.CompletedTask; }
        public Task AddWallSectionAsync(string name, string mat, double t, string shellType, CancellationToken ct = default) { CallLog.Add($"add_wall:{name}"); return Task.CompletedTask; }
        public Task<string> AddPointAsync(string name, double x, double y, double z, CancellationToken ct = default) { CallLog.Add($"add_pt:{name}"); return Task.FromResult(name); }
        public Task<string> AddFrameAsync(string name, string i, string j, string sec, CancellationToken ct = default) { CallLog.Add($"add_frame:{name}"); return Task.FromResult(name); }
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pts, string prop, CancellationToken ct = default) { CallLog.Add($"add_area:{name}"); return Task.FromResult(name); }
        public Task AddDiaphragmAsync(string name, bool sr, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddPierLabelAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddSpandrelLabelAsync(string name, bool ms, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaDiaphragmAsync(string a, string d, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaPierAsync(string a, string p, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaSpandrelAsync(string a, string s, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignRestraintAsync(string p, IReadOnlyList<bool> dofs, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadPatternAsync(string name, string type, double swm, CancellationToken ct = default) => AddLoadPatternAsync(name, type, swm, true, ct);
        public Task AddLoadPatternAsync(string name, string type, double swm, bool addAnalysisCase, CancellationToken ct = default) { CallLog.Add($"add_pattern:{name}:addCase={addAnalysisCase}"); return Task.CompletedTask; }
        public Task AddGridSystemAsync(string name, double ox, double oy, double rz, CancellationToken ct = default) { CallLog.Add($"add_grid:{name}"); return Task.CompletedTask; }
        public Task SetStoriesAsync(IReadOnlyList<string> n, IReadOnlyList<double> h, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddStaticLoadCaseAsync(string n, string p, double sf, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadCombinationAsync(string n, int t, IReadOnlyList<string> c, IReadOnlyList<double> sf, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetMassSourceAsync(bool e, bool a, bool l, IReadOnlyList<string> p, IReadOnlyList<double> m, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignPointLoadAsync(string p, string pat, IReadOnlyList<double> v, bool r, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaUniformLoadAsync(string a, string pat, double v, bool r, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveAsAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(CancellationToken ct = default) => Task.FromResult<(IReadOnlyList<PointInfo>, IReadOnlyList<PointRestraintInfo>)>(([], []));
        public Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FrameInfo>>([new FrameInfo("F1", "P1", "P2", "B300x500", null)]);
        public Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AreaInfo>>([]);
        public Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LinkInfo>>([]);
        public Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GridSystemInfo>>([]);
        public Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(string objectType, string name, CancellationToken ct = default) => Task.FromResult<ObjectDetailsInfo?>(null);
        public Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(IReadOnlyCollection<string> objectTypes, CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<(string, string), string?>>(new Dictionary<(string, string), string?>());

        public Task<IReadOnlyList<RebarBarDefinition>> ReadAvailableRebarSizesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RebarBarDefinition>>([]);
        public Task<ConcreteBeamRebarReadback> SetConcreteBeamRebarAsync(ConcreteBeamRebarDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConcreteBeamRebarReadback> ReadConcreteBeamRebarAsync(string s, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConcreteColumnRebarReadback> SetConcreteColumnRebarAsync(ConcreteColumnRebarDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConcreteColumnRebarReadback> ReadConcreteColumnRebarAsync(string s, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConcreteRebarDesignType> ReadSectionRebarTypeAsync(string s, CancellationToken ct = default) => Task.FromResult(ConcreteRebarDesignType.Beam);
        public Task<FrameDesignClassificationInfo> ReadFrameDesignClassificationAsync(string f, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FrameDesignClassificationInfo> SetFrameDesignProcedureAsync(string f, FrameDesignProcedure p, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConcreteDesignCodeInfo> ReadDesignCodeAsync(ConcreteDesignDomain d, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignCodeInfo(d.ToString(), "ACI 318-19"));
        public Task<ConcreteDesignCodeInfo> SetDesignCodeAsync(ConcreteDesignDomain d, string c, CancellationToken ct = default) { CallLog.Add($"set_design_code:{d}:{c}"); return Task.FromResult(new ConcreteDesignCodeInfo(d.ToString(), c)); }
        public Task<DesignStrengthComboSelection> ReadDesignStrengthCombosAsync(ConcreteDesignDomain d, CancellationToken ct = default) => Task.FromResult(new DesignStrengthComboSelection(d.ToString(), ["COMB1"], "DatabaseTables"));
        public Task SetDesignStrengthComboAsync(ConcreteDesignDomain d, string c, bool s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ConcreteDesignOverwriteInfo> ReadConcreteDesignOverwriteAsync(string f, int i, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignOverwriteInfo(f, "ACI 318-19", i, 2, false));
        public Task<ConcreteDesignOverwriteInfo> SetConcreteDesignOverwriteAsync(string f, int i, double v, CancellationToken ct = default) { CallLog.Add($"set_overwrite:{f}:{i}={v}"); return Task.FromResult(new ConcreteDesignOverwriteInfo(f, "ACI 318-19", i, v, false)); }
        public Task<ConcreteDesignPreferenceInfo> ReadConcreteDesignPreferenceAsync(int i, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignPreferenceInfo("ACI 318-19", i, 0.32));
        public Task<ConcreteDesignPreferenceInfo> SetConcreteDesignPreferenceAsync(int i, double v, CancellationToken ct = default) { CallLog.Add($"set_pref:{i}={v}"); return Task.FromResult(new ConcreteDesignPreferenceInfo("ACI 318-19", i, v)); }
        public Task<ConcreteDesignPreferencesReport> ReadAllConcreteDesignPreferencesAsync(CancellationToken ct = default) => Task.FromResult(new ConcreteDesignPreferencesReport("ACI 318-19", "ACI318_19", [new ConcreteDesignPreferenceItemInfo("ACI 318-19", 8, "design_system_sds", "Design System Sds", 0.32, null)], ["COMB1"]));
        public Task<ConcreteDesignFrameOverwritesReport> ReadConcreteDesignFrameOverwritesAsync(string f, IReadOnlyList<int>? items = null, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignFrameOverwritesReport(f, "ACI 318-19", "ACI318_19", [new ConcreteDesignOverwriteItemInfo(f, "ACI 318-19", 1, "framing_type", "Framing type", ConcreteDesignCodeSchema.SourceUserOverwrite, false, 2, 2, "Sway Intermediate")]));
        public Task<ConcreteDesignBulkOverwriteResult> SetConcreteDesignOverwritesBulkAsync(IReadOnlyList<string> fs, int i, double v, CancellationToken ct = default) { CallLog.Add($"set_overwrite_bulk:{fs.Count}:{i}={v}"); return Task.FromResult(new ConcreteDesignBulkOverwriteResult("ACI 318-19", i, "framing_type", "frames", fs.Count, false)); }
        public Task<ConcreteDesignBulkOverwriteResult> SetConcreteDesignOverwriteByGroupAsync(string g, int i, double v, CancellationToken ct = default) { CallLog.Add($"set_overwrite_group:{g}:{i}={v}"); return Task.FromResult(new ConcreteDesignBulkOverwriteResult("ACI 318-19", i, "framing_type", "group", 1, false)); }
        public Task<ConcreteDesignOverwriteItemInfo> ResetConcreteDesignOverwriteAsync(string f, int i, CancellationToken ct = default) { CallLog.Add($"reset_overwrite:{f}:{i}"); return Task.FromResult(new ConcreteDesignOverwriteItemInfo(f, "ACI 318-19", i, "framing_type", "Framing type", ConcreteDesignCodeSchema.SourceProgramDefault, true, null, 0, "Program Default")); }
        public Task<ConcreteDesignBulkOverwriteResult> ResetConcreteDesignOverwriteByGroupAsync(string g, int i, CancellationToken ct = default) { CallLog.Add($"reset_overwrite_group:{g}:{i}"); return Task.FromResult(new ConcreteDesignBulkOverwriteResult("ACI 318-19", i, "framing_type", "group", 1, true)); }
        public Task<IReadOnlyList<DetailedFrameSectionInfo>> ReadDetailedFrameSectionsAsync(string? f = null, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DetailedFrameSectionInfo>>([]);
        public Task<DetailedFrameSectionInfo> ReadDetailedFrameSectionAsync(string s, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DesignCapabilityStatusResult> RunShearWallDesignAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<ShearWallPierDesignSummary>> ReadShearWallPierSummaryAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ShearWallPierDesignSummary>>([]);
        public Task<IReadOnlyList<ShearWallSpandrelDesignSummary>> ReadShearWallSpandrelSummaryAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ShearWallSpandrelDesignSummary>>([]);
        public Task RunConcreteSlabDesignAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<SlabPunchingShearReport> ReadSlabPunchingShearAsync(string g = "", CancellationToken ct = default) => throw new NotImplementedException();

        public Task<LoadCaseDeletionResult> DeleteLoadCaseSafeAsync(string c, CancellationToken ct = default) { CallLog.Add($"delete_case:{c}"); return Task.FromResult(new LoadCaseDeletionResult(c, true, [])); }
        public Task<AutoSeismicAsce716Definition> ReadAutoSeismicAsce716Async(string p, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AutoSeismicAsce716Definition> SetAutoSeismicAsce716Async(AutoSeismicAsce716Definition d, bool u = true, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AutoSeismicAsce722Definition> ReadAutoSeismicAsce722Async(string p, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AutoSeismicAsce722Definition> SetAutoSeismicAsce722Async(AutoSeismicAsce722Definition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListResponseSpectrumFunctionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<ResponseSpectrumFunctionCurve> ReadResponseSpectrumFunctionCurveAsync(string f, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<UserResponseSpectrumFunctionDefinition> ReadUserResponseSpectrumFunctionAsync(string f, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<UserResponseSpectrumFunctionDefinition> SetUserResponseSpectrumFunctionAsync(UserResponseSpectrumFunctionDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Asce716ResponseSpectrumFunctionDefinition> ReadAsce716ResponseSpectrumFunctionAsync(string f, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Asce716ResponseSpectrumFunctionDefinition> SetAsce716ResponseSpectrumFunctionAsync(Asce716ResponseSpectrumFunctionDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Asce722ResponseSpectrumFunctionDefinition> ReadAsce722ResponseSpectrumFunctionAsync(string f, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Asce722ResponseSpectrumFunctionDefinition> SetAsce722ResponseSpectrumFunctionAsync(Asce722ResponseSpectrumFunctionDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ResponseSpectrumLoadCaseDefinition> ReadResponseSpectrumLoadCaseAsync(string c, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ResponseSpectrumLoadCaseDefinition> SetResponseSpectrumLoadCaseAsync(ResponseSpectrumLoadCaseDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StaticLinearLoadCaseDefinition> ReadStaticLinearLoadCaseAsync(string c, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StaticLinearLoadCaseDefinition> SetStaticLinearLoadCaseAsync(StaticLinearLoadCaseDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModalEigenCaseDefinition> ReadModalEigenCaseAsync(string c, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModalEigenCaseDefinition> SetModalEigenCaseAsync(ModalEigenCaseDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModalRitzCaseDefinition> ReadModalRitzCaseAsync(string c, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModalRitzCaseDefinition> SetModalRitzCaseAsync(ModalRitzCaseDefinition d, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<LoadCaseDetails> ReadLoadCaseDetailsAsync(string c, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<LoadCombinationDetails> ReadLoadCombinationDetailsAsync(string c, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<LoadCombinationDetails>> ReadAllLoadCombinationDetailsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LoadCombinationDetails>>([]);
        public Task<IReadOnlyList<FrameDistributedLoadItem>> ReadFrameDistributedLoadsAsync(string f, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FrameDistributedLoadItem>>([]);
        public Task<IReadOnlyList<FrameDistributedLoadItem>> SetFrameDistributedLoadAsync(FrameDistributedLoadAssignment a, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteFrameDistributedLoadAsync(string f, string p, CancellationToken ct = default) => Task.CompletedTask;
        public Task<GlobalPDeltaOptions> ReadGlobalPDeltaOptionsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GlobalPDeltaOptions> SetGlobalPDeltaOptionsAsync(GlobalPDeltaOptions o, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StaticNonlinearGeometricNonlinearity> ReadStaticNonlinearGeometricNonlinearityAsync(string c, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StaticNonlinearGeometricNonlinearity> SetStaticNonlinearGeometricNonlinearityAsync(string c, int n, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<SetGridLinesResult> SetGridLinesAsync(SetGridLinesRequest r, CancellationToken ct = default) { CallLog.Add($"set_grid_lines:{r.GridSystemName}"); return Task.FromResult(new SetGridLinesResult(r.GridSystemName, 1, 1, 0, 0, 0, 0)); }
        public Task<IReadOnlyList<GroupDetailsInfo>> ReadGroupsWithMembersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GroupDetailsInfo>>([new GroupDetailsInfo("IMF_FRAMES", [new GroupAssignmentMember("Frame", "F1")])]);
        public Task SetGroupAsync(string name, int color = -1, CancellationToken ct = default) { CallLog.Add($"add_group:{name}"); return Task.CompletedTask; }
        public Task DeleteGroupAsync(string name, CancellationToken ct = default) { CallLog.Add($"delete_group:{name}"); return Task.CompletedTask; }
        public Task<GroupMembershipResult> SetGroupMembershipAsync(GroupMembershipRequest r, CancellationToken ct = default) { CallLog.Add($"assign_group:{r.GroupName}"); return Task.FromResult(new GroupMembershipResult(r.GroupName, r.ObjectType, r.ObjectNames.Count, r.Remove)); }
        public Task<UnusedDefinitionCleanupResult> CleanupUnusedDefinitionsAsync(UnusedDefinitionCleanupRequest r, CancellationToken ct = default) { CallLog.Add($"cleanup:dry={r.DryRun}"); return Task.FromResult(new UnusedDefinitionCleanupResult(r.DryRun, [], [], [], [], [])); }
    }
}
