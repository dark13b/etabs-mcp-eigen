using System.Text.Json;
using ETABSv1;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Etabs.Units;

namespace EtabsMcp.UnitTests;

public sealed class Phase4CoreFixesTests
{
    // -------------------------------------------------------------------------
    // GAP-01 (P0-03): Blank Model Defaults Discovery, Reuse & Conflict Guard
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Gap01_Blank_model_defaults_are_discovered_and_compatible_declarations_are_reused_without_etabs_error()
    {
        var session = ConnectedSession();
        var editor = new BlankDefaultsFakeEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));

        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddLoadPattern("Dead", "Dead", 1.0),
            BatchModelOperation.AddLoadPattern("Live", "Live", 0.0),
            BatchModelOperation.AddLoadPattern("SDL", "SuperDead", 0.0),
            BatchModelOperation.AddDiaphragm("D1", false),
            BatchModelOperation.AddPierLabel("P1"),
            BatchModelOperation.AddSpandrelLabel("S1", false),
            BatchModelOperation.AddLoadCase("Dead", "Dead", 1.0),
            BatchModelOperation.AddLoadCombo("1.2D+1.6L", 0, ["Dead", "Live"], [1.2, 1.6])
        };

        var result = await service.ExecuteBatchAsync(ops, ResultDetail.Full);

        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Equal(ops.Length, result.AppliedCount);
        Assert.NotNull(result.AppliedSteps);
        Assert.NotNull(result.ReusedExistingDefaults);

        // Compatible defaults must be reused without invoking ETABS Add* (which would fail with ret=1).
        Assert.DoesNotContain("add_load_pattern:Dead", editor.Calls);
        Assert.DoesNotContain("add_load_pattern:Live", editor.Calls);
        Assert.DoesNotContain("add_diaphragm:D1", editor.Calls);
        Assert.DoesNotContain("add_pier_label:P1", editor.Calls);
        Assert.DoesNotContain("add_spandrel_label:S1", editor.Calls);
        Assert.DoesNotContain("add_load_case:Dead", editor.Calls);

        // New symbols must still be created normally.
        Assert.Contains("add_load_pattern:SDL", editor.Calls);
        Assert.Contains("add_load_combo:1.2D+1.6L", editor.Calls);

        // Reused steps must record reused_existing_default = true in both model and JSON output.
        var deadStep = result.AppliedSteps!.Single(s => s.Op == "add_load_pattern" && s.Name == "Dead");
        Assert.True(deadStep.ReusedExistingDefault);
        var json = JsonSerializer.Serialize(deadStep);
        Assert.Contains("\"reused_existing_default\":true", json, StringComparison.Ordinal);

        var sdlStep = result.AppliedSteps!.Single(s => s.Op == "add_load_pattern" && s.Name == "SDL");
        Assert.Null(sdlStep.ReusedExistingDefault);
    }

    [Fact]
    public async Task Gap01_Blank_model_defaults_can_be_referenced_directly_in_batch_without_redeclaration()
    {
        var session = ConnectedSession();
        var editor = new BlankDefaultsFakeEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));

        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddLoadCombo("1.4D", 0, ["Dead"], [1.4]),
            BatchModelOperation.SetMassSource(true, false, true, ["Dead", "Live"], [1.0, 0.25])
        };

        var result = await service.ExecuteBatchAsync(ops, ResultDetail.Full);

        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Contains("add_load_combo:1.4D", editor.Calls);
        Assert.Contains("set_mass_source", editor.Calls);
    }

    [Fact]
    public async Task Gap01_Incompatible_default_declaration_fails_before_mutation_with_CONFLICTING_EXISTING_DEFINITION()
    {
        var session = ConnectedSession();
        var editor = new BlankDefaultsFakeEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));

        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddLoadPattern("Dead", "Dead", 0.0), // Conflicts with native Dead (SWM=1.0)
            BatchModelOperation.AddDiaphragm("D1", true),            // Conflicts with native D1 (semiRigid=false)
            BatchModelOperation.AddSpandrelLabel("S1", true),        // Conflicts with native S1 (isMultiStory=false)
            BatchModelOperation.AddLoadCase("Modal", "Dead", 1.0)    // Conflicts with native Modal case
        };

        var result = await service.ExecuteBatchAsync(ops, ResultDetail.Full);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(ModelEditingService.ConflictingExistingDefinitionErrorCode, result.ErrorCode);
        Assert.Contains("CONFLICTING_EXISTING_DEFINITION", result.Error);
        Assert.NotNull(result.ValidationErrors);
        Assert.Equal(4, result.ValidationErrors!.Count);
        Assert.All(result.ValidationErrors!, e => Assert.Equal("CONFLICTING_EXISTING_DEFINITION", e.Code));
        Assert.Empty(editor.Calls);
    }

    [Fact]
    public async Task Gap01_Incompatible_default_updates_only_when_reuseOrUpdateExisting_is_explicitly_true()
    {
        var session = ConnectedSession();
        var editor = new BlankDefaultsFakeEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));

        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddLoadPattern("Dead", "SuperDead", 0.0) with { ReuseOrUpdateExisting = true },
            BatchModelOperation.AddDiaphragm("D1", true) with { ReuseOrUpdateExisting = true }
        };

        var result = await service.ExecuteBatchAsync(ops, ResultDetail.Full);

        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Contains("update_load_pattern:Dead:SuperDead:0", editor.Calls);
        Assert.Contains("add_diaphragm:D1:True", editor.Calls);
        Assert.All(result.AppliedSteps!, step => Assert.True(step.UpdatedExistingDefault));
    }

    [Fact]
    public async Task Gap01_Existing_opened_model_still_refuses_batch_mutation_even_with_reuseOrUpdateExisting()
    {
        var session = ConnectedSession();
        session.OpenModel(@"C:\Models\existing_production.edb");
        var editor = new BlankDefaultsFakeEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));

        var ex = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.ExecuteBatchAsync([BatchModelOperation.AddLoadPattern("Dead", "Dead", 1.0) with { ReuseOrUpdateExisting = true }]));

        Assert.Equal(ErrorCode.InvalidSessionState, ex.Code);
        Assert.Empty(editor.Calls);
    }

    // -------------------------------------------------------------------------
    // GAP-14: Story Enumeration Off-By-One (GetStories_2)
    // -------------------------------------------------------------------------

    [Fact]
    public void Gap14_MapStoriesFromGetStories2_preserves_base_elevation_and_never_drops_top_story()
    {
        var names = new[] { "L1", "L2", "L3", "L4", "L5" };
        var elevations = new[] { 4.0, 7.5, 11.0, 14.5, 18.0 };
        var heights = new[] { 4.0, 3.5, 3.5, 3.5, 3.5 };
        var isMaster = new[] { true, false, false, false, false };
        var similarTo = new[] { "", "L1", "L1", "L1", "L1" };

        var stories = EtabsGateway.MapStoriesFromGetStories2(
            baseElevation: 0.0,
            storyCount: 5,
            names,
            elevations,
            heights,
            isMaster,
            similarTo,
            EngineeringUnit.Meter);

        Assert.Equal(6, stories.Length);
        Assert.Equal("Base", stories[0].Name);
        Assert.Equal(0.0, stories[0].Elevation.Value, 6);
        Assert.Equal(0.0, stories[0].Height.Value, 6);
        Assert.Equal("L1", stories[1].Name);
        Assert.Equal("L5", stories[^1].Name);
        Assert.Equal(18.0, stories[^1].Elevation.Value, 6);
        Assert.Equal(3.5, stories[^1].Height.Value, 6);
    }

    [Fact]
    public void Gap14_MapStoriesFromGetStories2_preserves_nonzero_base_elevation_and_converts_units()
    {
        var stories = EtabsGateway.MapStoriesFromGetStories2(
            baseElevation: -10.0,
            storyCount: 2,
            ["Story1", "Roof"],
            [2.0, 14.0],
            [12.0, 12.0],
            [true, false],
            ["", "Story1"],
            EngineeringUnit.Foot);

        Assert.Equal(3, stories.Length);
        Assert.Equal("Base", stories[0].Name);
        Assert.Equal(-10.0 * 0.3048, stories[0].Elevation.Value, 6);
        Assert.Equal("Roof", stories[2].Name);
        Assert.Equal(14.0 * 0.3048, stories[2].Elevation.Value, 6);
    }

    // -------------------------------------------------------------------------
    // GAP-16: Full CSI eUnits Support
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("lb-in-F", eUnits.lb_in_F)]
    [InlineData("lb_in_F", eUnits.lb_in_F)]
    [InlineData("lb-ft-F", eUnits.lb_ft_F)]
    [InlineData("kip-in-F", eUnits.kip_in_F)]
    [InlineData("kip-ft-F", eUnits.kip_ft_F)]
    [InlineData("kN-mm-C", eUnits.kN_mm_C)]
    [InlineData("kN-m-C", eUnits.kN_m_C)]
    [InlineData("kN-cm-C", eUnits.kN_cm_C)]
    [InlineData("kgf-mm-C", eUnits.kgf_mm_C)]
    [InlineData("kgf-m-C", eUnits.kgf_m_C)]
    [InlineData("kgf-cm-C", eUnits.kgf_cm_C)]
    [InlineData("N-mm-C", eUnits.N_mm_C)]
    [InlineData("N-m-C", eUnits.N_m_C)]
    [InlineData("N_m_C", eUnits.N_m_C)]
    [InlineData("N-cm-C", eUnits.N_cm_C)]
    [InlineData("Ton-mm-C", eUnits.Ton_mm_C)]
    [InlineData("Ton-m-C", eUnits.Ton_m_C)]
    [InlineData("tonf-m-C", eUnits.Ton_m_C)]
    [InlineData("Ton-cm-C", eUnits.Ton_cm_C)]
    public void Gap16_ParseUnits_supports_all_16_CSI_eUnits_and_converts_cleanly(string input, eUnits expected)
    {
        var parsed = EtabsUnitConverter.ParseUnits(input);
        Assert.Equal(expected, parsed);

        var (force, length, temp) = EtabsUnitConverter.ToComponents(parsed);
        var f = EtabsUnitConverter.CanonicalForce(1.0, force);
        var l = EtabsUnitConverter.CanonicalLength(1.0, length);
        var t = EtabsUnitConverter.CanonicalTemperatureChange(1.0, temp);

        Assert.True(f.Value > 0 && double.IsFinite(f.Value));
        Assert.True(l.Value > 0 && double.IsFinite(l.Value));
        Assert.True(t.Value > 0 && double.IsFinite(t.Value));
    }

    [Fact]
    public void Gap16_ParseUnits_rejects_invalid_unit_string()
    {
        var ex = Assert.Throws<EtabsMcpException>(() => EtabsUnitConverter.ParseUnits("psi-ft-K"));
        Assert.Equal(ErrorCode.InvalidUnits, ex.Code);
    }

    // -------------------------------------------------------------------------
    // GAP-19: Save/Reopen Analysis & Design Result Persistence
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Gap19_SaveModelInPlace_preserves_ResultsFresh_while_SaveAs_to_new_path_truthfully_invalidates_and_warns()
    {
        var root = Path.Combine(Path.GetTempPath(), $"etabs-gap19-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var firstPath = Path.Combine(root, "model_v1.edb");
            var secondPath = Path.Combine(root, "model_v2.edb");

            var session = ConnectedSession();
            var editor = new BlankDefaultsFakeEditor();
            var service = new ModelEditingService(editor, session, new PathAllowlist([root]));

            await service.CreateModelAsync("kN-m-C");

            // Unsaved model cannot be saved in place yet.
            var unsavedErr = await Assert.ThrowsAsync<EtabsMcpException>(() => service.SaveModelInPlaceAsync());
            Assert.Equal(ErrorCode.InvalidSessionState, unsavedErr.Code);

            // Initial Save-As binds model to firstPath.
            var firstSave = await service.SaveAsWithDetailsAsync(firstPath);
            Assert.False(firstSave.InPlace);
            Assert.Equal(firstPath, session.Snapshot.ModelPath);

            // Simulate analysis completing -> ResultsFresh = true.
            session.StartAnalysis();
            session.CompleteAnalysis();
            var revBeforeSave = session.Snapshot.ModelRevision;
            Assert.True(session.Snapshot.ResultsFresh);

            // In-place save via SaveModelInPlaceAsync calls File.Save("") and preserves ResultsFresh!
            var inPlace = await service.SaveModelInPlaceAsync();
            Assert.True(inPlace.InPlace);
            Assert.True(inPlace.ResultsFreshPreserved);
            Assert.Null(inPlace.Warning);
            Assert.True(session.Snapshot.ResultsFresh);
            Assert.Equal(revBeforeSave, session.Snapshot.ModelRevision);
            Assert.Contains("save_in_place", editor.Calls);

            // Calling SaveAsWithDetailsAsync with the already-bound path also uses in-place save!
            var samePathSave = await service.SaveAsWithDetailsAsync(firstPath);
            Assert.True(samePathSave.InPlace);
            Assert.True(samePathSave.ResultsFreshPreserved);
            Assert.True(session.Snapshot.ResultsFresh);

            // Calling SaveAsWithDetailsAsync with a NEW path calls File.Save(secondPath), sets ResultsFresh=false, and warns.
            var newPathSave = await service.SaveAsWithDetailsAsync(secondPath);
            Assert.False(newPathSave.InPlace);
            Assert.False(newPathSave.ResultsFreshPreserved);
            Assert.False(session.Snapshot.ResultsFresh);
            Assert.Contains("sidecar", newPathSave.Warning, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"save_as:{secondPath}", editor.Calls);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    // -------------------------------------------------------------------------
    // GAP-23: query_design_summary Frame Cap Removed, All-Frames & Aggregation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Gap23_DesignResultsService_allows_more_than_50_frames_and_omitted_frameNames_for_all_frames()
    {
        var session = ConnectedSession();
        session.OpenModel(@"C:\Models\tower.edb");
        var gateway = new ManyFrameDesignGateway(frameCount: 75);
        var service = new DesignResultsService(gateway, session);

        // 1) Explicit list of 75 frames (> old cap of 50) must succeed.
        var explicit75 = Enumerable.Range(1, 75).Select(i => $"C{i}").ToArray();
        var col75 = await service.GetConcreteColumnSummaryResultAsync(null, explicit75);
        Assert.Equal(75, col75.Rows.Count);

        // 2) Omitted (null) or empty ([]) frameNames queries all frames via "" sentinel.
        var allColumns = await service.GetConcreteColumnSummaryResultAsync(null, null);
        Assert.Equal(75, allColumns.Rows.Count);
        Assert.Contains(string.Empty, gateway.RequestedColumnTargets);

        var allBeams = await service.GetConcreteBeamSummaryResultAsync(null, []);
        Assert.Equal(75, allBeams.Rows.Count);
        Assert.Contains(string.Empty, gateway.RequestedBeamTargets);

        var allSteel = await service.GetSteelSummaryResultAsync(null, null);
        Assert.Equal(75, allSteel.Rows.Count);
        Assert.Contains(string.Empty, gateway.RequestedSteelTargets);

        // 3) Aggregation excludes Design-mode zero PMM placeholders and paginates accurately.
        var grossAreas = Enumerable.Range(1, 75).ToDictionary(i => $"C{i}", _ => 0.25);
        var page1 = DesignResultsService.AggregateConcreteColumnSummaries(allColumns.Rows, offset: 0, limit: 20, grossAreas);
        Assert.Equal(75, page1.TotalFrames);
        Assert.Equal(20, page1.Frames.Count);
        Assert.True(page1.HasMore);
        Assert.NotNull(page1.MaxPmmRatio);
        Assert.True(page1.MaxPmmRatio > 0.0);
        Assert.NotNull(page1.MaxRho);
        Assert.True(page1.MaxRho > 0.0);
        Assert.Equal(1, page1.FramesWithErrors);
        Assert.Contains("Overstressed", page1.Errors);

        var lastPage = DesignResultsService.AggregateConcreteColumnSummaries(allColumns.Rows, offset: 60, limit: 20, grossAreas);
        Assert.Equal(15, lastPage.Frames.Count);
        Assert.False(lastPage.HasMore);
    }

    // -------------------------------------------------------------------------
    // SEC-01, SEC-03, DEF-01, DEF-02, G14 Hardening Regression Tests
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Sec01_SaveModelInPlace_rejects_existing_or_attached_model_not_created_by_create_model()
    {
        var root = Path.Combine(Path.GetTempPath(), $"etabs-sec01-existing-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var existingPath = Path.Combine(root, "existing_prod.edb");

            var session = ConnectedSession();
            session.OpenModel(existingPath);
            var editor = new BlankDefaultsFakeEditor();
            var service = new ModelEditingService(editor, session, new PathAllowlist([root]));

            var ex = await Assert.ThrowsAsync<EtabsMcpException>(() => service.SaveModelInPlaceAsync());
            Assert.Equal(ErrorCode.InvalidSessionState, ex.Code);
            Assert.Empty(editor.Calls);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Sec01_SaveModelInPlace_rejects_model_path_outside_allowlisted_roots()
    {
        var allowedRoot = Path.Combine(Path.GetTempPath(), $"etabs-sec01-allowed-{Guid.NewGuid():N}");
        var outsideRoot = Path.Combine(Path.GetTempPath(), $"etabs-sec01-outside-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(allowedRoot);
            Directory.CreateDirectory(outsideRoot);
            var outsidePath = Path.Combine(outsideRoot, "escape.edb");

            var session = ConnectedSession();
            var editor = new BlankDefaultsFakeEditor();
            var service = new ModelEditingService(editor, session, new PathAllowlist([allowedRoot]));

            await service.CreateModelAsync("kN-m-C");
            session.MarkModelMutated(outsidePath);

            var ex = await Assert.ThrowsAsync<EtabsMcpException>(() => service.SaveModelInPlaceAsync());
            Assert.Equal(ErrorCode.PathNotAllowed, ex.Code);
            Assert.DoesNotContain("save_in_place", editor.Calls);
        }
        finally
        {
            if (Directory.Exists(allowedRoot)) Directory.Delete(allowedRoot, true);
            if (Directory.Exists(outsideRoot)) Directory.Delete(outsideRoot, true);
        }
    }

    [Fact]
    public void Sec03_ValidateDatabaseTableApplyResult_sanitizes_control_chars_and_caps_import_log_length()
    {
        var rawLog = "Error\r\n\t\0Line " + new string('X', 500);
        var result = new DatabaseTableApplyResult(0, 1, 0, 0, rawLog);

        var ex = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateDatabaseTableApplyResult("Test Table", 0, result));

        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
        Assert.DoesNotContain('\r', ex.Message);
        Assert.DoesNotContain('\n', ex.Message);
        Assert.DoesNotContain('\t', ex.Message);
        Assert.DoesNotContain('\0', ex.Message);
        Assert.True(ex.Message.Length < 400, $"Expected sanitized message to be length-capped, got {ex.Message.Length} chars.");
    }

    [Fact]
    public void Def01_AutoMesh_defaults_empty_Restraints_and_canonicalizes_MeshOption_aliases()
    {
        string[] floorFields = ["UniqueName", "MeshOption", "N1", "N2", "AtBeams", "AtWalls", "AtGrids", "Submesh", "SubmeshSize", "Restraints"];
        var (floorRecs, floorData) = EtabsGateway.BuildFloorAutoMeshTableUpdate(
            floorFields,
            existingRecords: 0,
            existingData: [],
            [new FloorAutoMeshOption("S1", "Auto Cookie Cut Object into Structural Elements", Submesh: true, SubmeshSizeMeters: 1.0)],
            eLength.m);
        Assert.Equal(1, floorRecs);
        Assert.Equal("No", floorData[9]);

        string[] wallFields = ["UniqueName", "MeshOption", "Nv", "Nh", "Restraints"];
        var (wallRecs, wallData) = EtabsGateway.BuildWallAutoMeshTableUpdate(
            wallFields,
            existingRecords: 0,
            existingData: [],
            [new WallAutoMeshOption("W1", "Default")]);
        Assert.Equal(1, wallRecs);
        Assert.Equal("Yes", wallData[4]);

        Assert.True(EtabsGateway.AreAutoMeshOptionsEquivalent("Auto Cookie Cut", "Auto Cookie Cut Object into Structural Elements"));
        Assert.True(EtabsGateway.AreAutoMeshOptionsEquivalent("Mesh N1 x N2", "Mesh Object into this Number of Objects"));
        Assert.True(EtabsGateway.AreAutoMeshOptionsEquivalent("No Auto Meshing", "None"));
        Assert.False(EtabsGateway.AreAutoMeshOptionsEquivalent("Default", "Auto Cookie Cut"));
    }

    [Fact]
    public void Def02_ParseGlobalFloorAutoMeshTable_handles_omitted_Localized_and_MergeJoints_for_General()
    {
        string[] fields = ["MeshOpt", "MaxMeshSize"];
        string[] data = ["General", "1.25"];

        var parsed = EtabsGateway.ParseGlobalFloorAutoMeshTable(fields, 1, data, eLength.m);
        Assert.Equal("General", parsed.MeshOption);
        Assert.False(parsed.Localized);
        Assert.False(parsed.MergeJoints);
        Assert.Equal(1.25, parsed.MaxMeshSizeMeters, 6);
    }

    [Fact]
    public void G14_UpsertAutoSeismicAsce722Rows_omits_Parameters_MethodType_rejected_by_ETABS_22_7()
    {
        string[] fieldKeys = ["Name", "IsAuto", "XDir", "XDirPlusE", "XDirMinusE", "YDir", "YDirPlusE", "YDirMinusE", "EccRatio", "PeriodType", "MethodType", "Sds", "Sd1", "TL", "R", "I", "Omega", "Cd"];
        var def = new AutoSeismicAsce722Definition(
            PatternName: "EQX",
            Directions: new AutoSeismicDirections(true, false, false, false, false, false),
            EccentricityRatio: 0.05,
            PeriodType: "Approximate",
            R: 8.0,
            ImportanceFactor: 1.0,
            Omega0: 3.0,
            Cd: 5.5,
            MethodType: "Parameters",
            Sds: 0.8,
            Sd1: 0.4,
            TlSeconds: 8.0);

        var rows = EtabsGateway.UpsertAutoSeismicAsce722Rows(fieldKeys, [], def);
        Assert.Single(rows);
        Assert.Equal(string.Empty, rows[0]["MethodType"]);
    }

    private static SessionStateMachine ConnectedSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        return session;
    }

    private sealed class BlankDefaultsFakeEditor : IEtabsModelEditor
    {
        public List<string> Calls { get; } = [];

        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<ExistingModelSymbols> ReadExistingModelSymbolsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ExistingModelSymbols(
                LoadPatterns:
                [
                    new ExistingLoadPatternSymbol("Dead", "Dead", 1.0),
                    new ExistingLoadPatternSymbol("Live", "Live", 0.0)
                ],
                LoadCases: ["Dead", "Live", "Modal"],
                Diaphragms: [new ExistingDiaphragmSymbol("D1", false)],
                PierLabels: ["P1"],
                SpandrelLabels: [new ExistingSpandrelSymbol("S1", false)],
                Materials: ["A992Fy50", "4000Psi"],
                FrameSections: ["ConcCol", "ConcBm"],
                AreaSections: ["Slab1", "Wall1"],
                LoadCombinations: []));

        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_material:{name}");
            return Task.CompletedTask;
        }

        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_frame_section:{name}");
            return Task.CompletedTask;
        }

        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_slab_section:{name}");
            return Task.CompletedTask;
        }

        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_wall_section:{name}");
            return Task.CompletedTask;
        }

        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_point:{name}");
            return Task.FromResult(name);
        }

        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_frame:{name}");
            return Task.FromResult(name);
        }

        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_area:{name}");
            return Task.FromResult(name);
        }

        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_diaphragm:{name}:{semiRigid}");
            return Task.CompletedTask;
        }

        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_pier_label:{name}");
            return Task.CompletedTask;
        }

        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_spandrel_label:{name}:{isMultiStory}");
            return Task.CompletedTask;
        }

        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_load_pattern:{name}");
            return Task.CompletedTask;
        }

        public Task UpdateLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default)
        {
            Calls.Add($"update_load_pattern:{name}:{type}:{selfWeightMultiplier}");
            return Task.CompletedTask;
        }

        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_load_case:{name}");
            return Task.CompletedTask;
        }

        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default)
        {
            Calls.Add($"add_load_combo:{name}");
            return Task.CompletedTask;
        }

        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default)
        {
            Calls.Add("set_mass_source");
            return Task.CompletedTask;
        }

        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls.Add($"save_as:{path}");
            return Task.CompletedTask;
        }

        public Task SaveModelInPlaceAsync(CancellationToken cancellationToken = default)
        {
            Calls.Add("save_in_place");
            return Task.CompletedTask;
        }
    }

    private sealed class ManyFrameDesignGateway(int frameCount) : IEtabsDesignGateway
    {
        public List<string> RequestedSteelTargets { get; } = [];
        public List<string> RequestedBeamTargets { get; } = [];
        public List<string> RequestedColumnTargets { get; } = [];

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            RequestedSteelTargets.Add(frameName);
            if (string.IsNullOrEmpty(frameName))
            {
                return Task.FromResult<IReadOnlyList<SteelDesignSummary>>(
                    Enumerable.Range(1, frameCount).Select(i => MakeSteel($"S{i}", 0.5 + i * 0.005)).ToArray());
            }

            return Task.FromResult<IReadOnlyList<SteelDesignSummary>>([MakeSteel(frameName, 0.72)]);
        }

        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            RequestedBeamTargets.Add(frameName);
            if (string.IsNullOrEmpty(frameName))
            {
                return Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>(
                    Enumerable.Range(1, frameCount).Select(i => MakeBeam($"B{i}", 0.001 + i * 0.00001)).ToArray());
            }

            return Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([MakeBeam(frameName, 0.0015)]);
        }

        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            RequestedColumnTargets.Add(frameName);
            if (string.IsNullOrEmpty(frameName))
            {
                return Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>(
                    Enumerable.Range(1, frameCount).Select(i => MakeColumn(
                        $"C{i}",
                        designOption: i == 1 ? 2 : 1,
                        pmmRatio: i == 1 ? 0.0 : 0.4 + i * 0.005,
                        pmmArea: 0.0025 + i * 0.00002,
                        error: i == frameCount ? "Overstressed" : "No Messages")).ToArray());
            }

            return Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([MakeColumn(frameName, 1, 0.65, 0.003, "No Messages")]);
        }

        private static SteelDesignSummary MakeSteel(string name, double ratio) =>
            new(name, "Beam", "W14X30", "No Messages", "D1", new(ratio, "ratio"), new(0.1, "ratio"), new(0.4, "ratio"), new(0.1, "ratio"), "D1", new(0.2, "ratio"), "D1", new(0.1, "ratio"), true);

        private static ConcreteBeamDesignSummary MakeBeam(string name, double area) =>
            new(name, new(0.0, "m"), "D1", new(area, "m2"), new(area, "m2"), new(0.0005, "m2"), new(area, "m2"),
                "D1", new(area, "m2"), new(area, "m2"), new(0.0005, "m2"), new(area, "m2"),
                "D1", new(0.0004, "m2/m"), new(0.0004, "m2/m"), new(0.0002, "m2/m"), new(0.0004, "m2/m"),
                "D1", new(0.0, "m2"), "D1", new(0.0, "m2/m"), "No Messages", "No Messages", true);

        private static ConcreteColumnDesignSummary MakeColumn(string name, int designOption, double pmmRatio, double pmmArea, string error) =>
            new(name, designOption, new(0.0, "m"), "D1", new(pmmArea, "m2"), new(pmmRatio, "ratio"),
                "D1", new(0.0003, "m2/m"), "D1", new(0.0003, "m2/m"), error, "No Messages", true);
    }
}
