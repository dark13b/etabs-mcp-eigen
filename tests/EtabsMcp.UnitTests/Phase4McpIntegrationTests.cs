using System.Text.Json;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.UnitTests;

public sealed class Phase4McpIntegrationTests
{
    private static JsonElement Json(object value) =>
        JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone();

    [Fact]
    public async Task CreateModelBatch_Dispatches_All_Phase4_Extended_And_New_Operations()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        var editor = new RecordingModelEditor();
        var stiffness = new RecordingStiffnessGateway();
        var foundation = new RecordingFoundationGateway();
        var loading = new RecordingLoadingAnalysisGateway();
        var concrete = new RecordingConcreteDesignGateway();
        var paths = new PathAllowlist([@"C:\Models"]);

        var service = new ModelEditingService(editor, session, paths, stiffness, foundation, loading, concrete);
        await service.CreateModelAsync("kN-m-C");

        var ops = new List<BatchModelOperation>
        {
            // Extended add_material
            new("add_material", Name: "CONC35", Type: "Concrete", Values: [28000000, 0.2, 1e-5],
                UnitWeight: 24.5, MassDensity: 2.497, Fc: 35000, IsLightweight: false, FcsFactor: 1.0),
            // New set_material_properties
            new("set_material_properties", Name: "REBAR420", Type: "Rebar", Values: [200000000, 0.3, 1.17e-5],
                Fy: 420000, Fu: 620000, EFy: 462000, EFu: 682000),
            // Extended add_frame_section with modifiers + rebarBeam
            new("add_frame_section", Name: "B300X600", Ref: "CONC35", Values: [0.6, 0.3],
                Modifiers: [1, 1, 1, 0.01, 0.35, 0.35, 1, 1],
                ConcreteDesignType: "Beam",
                RebarBeam: Json(new { longitudinalRebarMaterial = "REBAR420", confinementRebarMaterial = "REBAR420", coverTopMeters = 0.04, coverBottomMeters = 0.04 })),
            // Extended add_frame_section with rebarColumn
            new("add_frame_section", Name: "C500X500", Ref: "CONC35", Values: [0.5, 0.5],
                ConcreteDesignType: "Column",
                RebarColumn: Json(new { longitudinalRebarMaterial = "REBAR420", confinementRebarMaterial = "REBAR420", coverMeters = 0.04, numberBarsAlong3Axis = 4, numberBarsAlong2Axis = 4 })),
            // Extended add_slab_section & add_wall_section with modifiers
            new("add_slab_section", Name: "SLAB200", Type: "ShellThin", Ref: "CONC35", Values: [0.2],
                Modifiers: [1, 1, 1, 0.25, 0.25, 0.25, 1, 1, 1, 1]),
            new("add_wall_section", Name: "WALL300", Type: "ShellThin", Ref: "CONC35", Values: [0.3],
                Modifiers: [0.7, 0.7, 0.7, 0.7, 0.7, 0.7, 1, 1, 1, 1]),
            // Points, extended add_frame, add_area
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddPoint("P2", 0, 0, 3.5),
            BatchModelOperation.AddPoint("P3", 6, 0, 3.5),
            BatchModelOperation.AddPoint("P4", 6, 6, 3.5),
            BatchModelOperation.AddPoint("P5", 0, 6, 3.5),
            new("add_frame", Name: "C1", Ref: "C500X500", Names: ["P1", "P2"],
                LocalAxisDegrees: 90.0, Modifiers: [1, 1, 1, 1, 0.7, 0.7, 1, 1]),
            BatchModelOperation.AddArea("S1", ["P2", "P3", "P4", "P5"], "SLAB200"),
            // Standalone modifiers & local axes
            new("assign_frame_modifiers", Target: "B300X600", Type: "section", Modifiers: [1, 1, 1, 0.01, 0.35, 0.35, 1, 1]),
            new("assign_frame_modifiers", Target: "C1", Type: "object", Modifiers: [1, 1, 1, 1, 0.7, 0.7, 1, 1]),
            new("assign_area_modifiers", Target: "SLAB200", Type: "section", Modifiers: [1, 1, 1, 0.25, 0.25, 0.25, 1, 1, 1, 1]),
            new("assign_area_modifiers", Target: "S1", Type: "object", Modifiers: [1, 1, 1, 0.3, 0.3, 0.3, 1, 1, 1, 1]),
            new("assign_frame_local_axes", Target: "C1", LocalAxisDegrees: 45.0, Names: ["P1", "P2"]),
            // Springs & auto-mesh & openings
            new("add_area_spring", Name: "SOIL_MAT", Type: "CompressionOnly", Values: [5000, 5000, 20000]),
            new("assign_area_spring", Target: "S1", Ref: "SOIL_MAT"),
            new("add_point_spring", Name: "PILE_K", Type: "Global", Values: [10000, 10000, 50000, 0, 0, 0]),
            new("assign_point_spring", Target: "P1", Ref: "PILE_K"),
            new("set_area_auto_mesh", Type: "floor", Target: "S1", Ref: "CookieCut", Grid: [4, 4]),
            new("set_area_auto_mesh", Type: "global", Ref: "General", Values: [1.0], Flags: [false, true]),
            new("add_area_opening", Name: "OP1", Xs: [1, 2, 2, 1], Ys: [1, 1, 2, 2], Zs: [3.5, 3.5, 3.5, 3.5]),
            new("set_area_opening", Target: "OP1", Flags: [true]),
            new("remove_area_opening", Target: "OP1"),
            // Seismic, RS, Modal, Multi-pattern load case, line load, P-Delta
            BatchModelOperation.AddLoadPattern("EQX", "Quake", 0),
            BatchModelOperation.AddLoadPattern("EQY", "Quake", 0),
            BatchModelOperation.AddLoadPattern("SDL", "SuperDead", 0),
            new("set_auto_seismic", Target: "EQX", Type: "ASCE7-16", Config: Json(new AutoSeismicAsce716Definition(
                "EQX", new AutoSeismicDirections(true, false, false, false, false, false), 0.05, 1, 1, 0.5, false, 10, 0, 8, 3, 5.5, 1.0, 1.2, 0.5, 8, 4, 1.0, 1.5))),
            new("set_auto_seismic", Target: "EQY", Type: "ASCE7-22", Config: Json(new AutoSeismicAsce722Definition(
                "EQY", new AutoSeismicDirections(false, false, false, true, false, false), 0.05, R: 8, ImportanceFactor: 1.0, Omega0: 3, Cd: 5.5, Sds: 0.8, Sd1: 0.4, TlSeconds: 8))),
            new("add_response_spectrum_function", Name: "RS_22", Type: "ASCE7-22", Config: Json(new Asce722ResponseSpectrumFunctionDefinition(
                "RS_22", 0.8, 0.4, 1.2, 0.6, 8.0, "D", 0.05))),
            new("set_modal_case", Name: "MODAL_EIG", Type: "Eigen", MaxModes: 18, MinModes: 1),
            new("add_load_case", Name: "GRAV_STATIC", Loads: Json(new[] { new StaticLinearLoadEntry("Load", "SDL", 1.0) })),
            new("add_response_spectrum_case", Name: "RSX", Ref: "MODAL_EIG", Config: Json(new ResponseSpectrumLoadCaseDefinition(
                "RSX", "MODAL_EIG", [new ResponseSpectrumLoadEntry("U1", "RS_22", 9.81)]))),
            BatchModelOperation.AddLoadCombo("ULS1", 0, ["GRAV_STATIC", "RSX"], [1.2, 1.0]),
            new("assign_frame_distributed_load", Target: "C1", Ref: "SDL", Values: [1, 10, 0, 1, 12.5, 12.5]),
            new("set_pdelta_options", Type: "IterativeBasedOnLoads", Names: ["SDL"], Values: [1.2]),
            // Concrete rebar standalone + design code/combos/overwrites
            new("set_concrete_rebar_beam", Target: "B300X600", RebarBeam: Json(new { longitudinalRebarMaterial = "REBAR420", confinementRebarMaterial = "REBAR420", coverTopMeters = 0.04, coverBottomMeters = 0.04 })),
            new("set_concrete_rebar_column", Target: "C500X500", RebarColumn: Json(new { longitudinalRebarMaterial = "REBAR420", confinementRebarMaterial = "REBAR420", coverMeters = 0.04 })),
            new("set_design_code", Type: "Concrete", Ref: "ACI 318-19"),
            new("set_design_combos", Type: "Concrete", Names: ["ULS1"], Flags: [true]),
            new("set_concrete_design_overwrite", Target: "C1", ComboType: 1, Values: [2.0])
        };

        var result = await service.ExecuteBatchAsync(ops, ResultDetail.Full);

        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Equal(ops.Count, result.AppliedCount);
        Assert.Contains("WriteMaterial:CONC35", stiffness.Calls);
        Assert.Contains("WriteMaterial:REBAR420", stiffness.Calls);
        Assert.Contains("SetFrameSectionModifiers:B300X600", stiffness.Calls);
        Assert.Contains("SetFrameObjectModifiers:C1", stiffness.Calls);
        Assert.Contains("SetAreaSectionModifiers:SLAB200", stiffness.Calls);
        Assert.Contains("SetAreaSectionModifiers:WALL300", stiffness.Calls);
        Assert.Contains("SetAreaObjectModifiers:S1", stiffness.Calls);
        Assert.Contains("SetFrameLocalAxes:C1:90", stiffness.Calls);
        Assert.Contains("SetFrameLocalAxes:C1:45", stiffness.Calls);
        Assert.Contains("SetAreaSpringProp:SOIL_MAT", foundation.Calls);
        Assert.Contains("AssignAreaSpring:S1->SOIL_MAT", foundation.Calls);
        Assert.Contains("SetPointSpringProp:PILE_K", foundation.Calls);
        Assert.Contains("AssignPointSpring:P1->PILE_K", foundation.Calls);
        Assert.Contains("SetFloorAutoMesh:S1", foundation.Calls);
        Assert.Contains("SetGlobalFloorAutoMesh:General", foundation.Calls);
        Assert.Contains("CreateOpeningByCoords:OP1", foundation.Calls);
        Assert.Contains("SetAreaOpening:OP1:True", foundation.Calls);
        Assert.Contains("DeleteAreaOpening:OP1", foundation.Calls);
        Assert.Contains("SetAutoSeismicAsce716:EQX", loading.Calls);
        Assert.Contains("SetAutoSeismicAsce722:EQY", loading.Calls);
        Assert.Contains("SetAsce722RsFunc:RS_22", loading.Calls);
        Assert.Contains("SetModalEigen:MODAL_EIG:18", loading.Calls);
        Assert.Contains("SetStaticLinear:GRAV_STATIC", loading.Calls);
        Assert.Contains("SetRsCase:RSX", loading.Calls);
        Assert.Contains("SetFrameDistLoad:C1:SDL", loading.Calls);
        Assert.Contains("SetPDelta:IterativeBasedOnLoads", loading.Calls);
        Assert.Contains("SetBeamRebar:B300X600", concrete.Calls);
        Assert.Contains("SetColumnRebar:C500X500", concrete.Calls);
        Assert.Contains("SetDesignCode:Concrete:ACI 318-19", concrete.Calls);
        Assert.Contains("SetDesignCombo:Concrete:ULS1:True", concrete.Calls);
        Assert.Contains("SetOverwrite:C1:1:2", concrete.Calls);
    }

    [Theory]
    [InlineData(OperatingMode.InspectOnly)]
    [InlineData(OperatingMode.Analysis)]
    public void PermissionPolicy_Blocks_EditModel_In_InspectOnly_And_Analysis_Modes(OperatingMode mode)
    {
        var policy = new PermissionPolicy(mode);
        var ex = Assert.Throws<EtabsMcpException>(() => policy.Demand(PermissionOperation.EditModel));
        Assert.Equal(ErrorCode.ModeForbidsOperation, ex.Code);
    }

    [Fact]
    public async Task ModelInspectionService_Enriches_Existing_Inventory_And_Supports_New_Phase4_Kinds()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\phase4.edb");

        var stiffness = new RecordingStiffnessGateway();
        var foundation = new RecordingFoundationGateway();
        var loading = new RecordingLoadingAnalysisGateway();
        var concrete = new RecordingConcreteDesignGateway();
        var inspection = new ModelInspectionService(
            new FakePhase4ModelReader(),
            session,
            stiffnessGateway: stiffness,
            foundationGateway: foundation,
            loadingAnalysisGateway: loading,
            concreteDesignGateway: concrete);

        var mats = await inspection.GetMaterialsDetailedPageAsync(null, 50);
        Assert.Single(mats.Items);
        Assert.Equal(35000, mats.Items[0].Fc);
        Assert.Equal(24.5, mats.Items[0].UnitWeight);

        var frameSecs = await inspection.GetFrameSectionsPageAsync(null, 50);
        Assert.Single(frameSecs.Items);
        Assert.Equal(ConcreteRebarDesignType.Beam, frameSecs.Items[0].ConcreteDesignType);
        Assert.Equal(0.6, frameSecs.Items[0].DepthT3?.Value);

        var slabSecs = await inspection.GetSlabSectionsDetailedPageAsync(null, 50);
        Assert.Single(slabSecs.Items);
        Assert.Equal(0.2, slabSecs.Items[0].Thickness?.Value);
        Assert.Equal(0.25, slabSecs.Items[0].Modifiers?.M11);

        var wallSecs = await inspection.GetWallSectionsDetailedPageAsync(null, 50);
        Assert.Single(wallSecs.Items);
        Assert.Equal(0.3, wallSecs.Items[0].Thickness?.Value);

        var areas = await inspection.GetAreasPageAsync(null, 50);
        Assert.Single(areas.Items);
        Assert.False(areas.Items[0].IsOpening);
        Assert.Equal("SOIL_MAT", areas.Items[0].SpringAssignment);
        Assert.NotNull(areas.Items[0].Modifiers);

        var loadCases = await inspection.GetLoadCasesDetailedPageAsync(null, 50);
        Assert.Single(loadCases.Items);
        Assert.Equal(12, loadCases.Items[0].MaxModes);

        var combos = await inspection.GetLoadCombinationsDetailedPageAsync(null, 50);
        Assert.Single(combos.Items);
        Assert.Equal(2, combos.Items[0].Terms?.Count);

        var autoLat = await inspection.GetAutoLateralDefinitionsPageAsync(null, 50);
        Assert.Single(autoLat.Items);
        Assert.NotNull(autoLat.Items[0].Asce722);
        Assert.Equal(8.0, autoLat.Items[0].Asce722!.R);

        var loads = await inspection.GetLoadAssignmentsPageAsync(null, 50, objectType: "frame");
        Assert.Single(loads.Items);
        Assert.Equal("SDL", loads.Items[0].Pattern);
        Assert.Equal(12.5, loads.Items[0].Components["start_value"].Value);

        // New Phase IV inventory kinds
        Assert.Single((await inspection.GetAreaSpringsPageAsync(null, 50)).Items);
        Assert.Single((await inspection.GetPointSpringsPageAsync(null, 50)).Items);
        var autoMesh = await inspection.GetAreaAutoMeshAsync();
        Assert.Equal(1.25, autoMesh.Global.MaxMeshSizeMeters);
        Assert.Single((await inspection.GetOpeningsPageAsync(null, 50)).Items);
        var pdelta = await inspection.GetPDeltaOptionsAsync();
        Assert.Equal("IterativeBasedOnLoads", pdelta.Method);
        Assert.Single((await inspection.GetResponseSpectrumFunctionsPageAsync(null, 50)).Items);
    }

    [Fact]
    public async Task GetObjectDetails_Enriches_Frame_Area_And_Point_With_Phase4_Metadata()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\phase4.edb");

        var inspection = new ModelInspectionService(
            new FakePhase4ModelReader(),
            session,
            stiffnessGateway: new RecordingStiffnessGateway(),
            foundationGateway: new RecordingFoundationGateway(),
            loadingAnalysisGateway: new RecordingLoadingAnalysisGateway(),
            concreteDesignGateway: new RecordingConcreteDesignGateway());

        var frame = await inspection.GetObjectDetailsAsync("frame", "B1");
        Assert.NotNull(frame.FrameEffectiveModifiers);
        Assert.NotNull(frame.FrameLocalAxes);
        Assert.Equal("P1", frame.FrameLocalAxes!.PointI);
        Assert.NotNull(frame.FrameDesignClassification);
        Assert.Single(frame.FrameDistributedLoads!);

        var area = await inspection.GetObjectDetailsAsync("area", "S1");
        Assert.NotNull(area.AreaEffectiveModifiers);
        Assert.False(area.IsOpening);
        Assert.Equal("SOIL_MAT", area.AreaSpringAssignment);
        Assert.NotNull(area.FloorAutoMesh);

        var point = await inspection.GetObjectDetailsAsync("point", "P1");
        Assert.NotNull(point.PointSpringAssignment);
        Assert.Equal("PILE_K", point.PointSpringAssignment!.SpringPropertyName);
    }

    [Fact]
    public async Task Def03_FormatObjectDetails_in_CompactWorkflow_preserves_all_Phase4_enriched_fields()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\phase4.edb");

        var inspection = new ModelInspectionService(
            new FakePhase4ModelReader(),
            session,
            stiffnessGateway: new RecordingStiffnessGateway(),
            foundationGateway: new RecordingFoundationGateway(),
            loadingAnalysisGateway: new RecordingLoadingAnalysisGateway(),
            concreteDesignGateway: new RecordingConcreteDesignGateway());

        var frame = await inspection.GetObjectDetailsAsync("frame", "B1");
        var frameCompact = CompactInspectionTableFactory.FormatObjectDetails([frame], 1, ResultDetail.Compact);
        Assert.NotNull(frameCompact.Table);
        var frameCols = frameCompact.Table!.Columns.ToList();
        Assert.Contains("frame_effective_modifiers", frameCols);
        Assert.Contains("frame_local_axes", frameCols);
        Assert.Contains("frame_design_classification", frameCols);
        Assert.Contains("frame_distributed_loads", frameCols);
        Assert.DoesNotContain("area_effective_modifiers", frameCols);
        Assert.NotNull(frameCompact.Table.Rows[0][frameCols.IndexOf("frame_effective_modifiers")]);
        Assert.NotNull(frameCompact.Table.Rows[0][frameCols.IndexOf("frame_local_axes")]);
        Assert.NotNull(frameCompact.Table.Rows[0][frameCols.IndexOf("frame_design_classification")]);
        Assert.NotNull(frameCompact.Table.Rows[0][frameCols.IndexOf("frame_distributed_loads")]);

        var area = await inspection.GetObjectDetailsAsync("area", "S1");
        var areaWithWall = area with { WallAutoMesh = new WallAutoMeshOption("S1", "Default", 2, 2, true) };
        var areaCompact = CompactInspectionTableFactory.FormatObjectDetails([areaWithWall], 1, ResultDetail.Compact);
        var areaCols = areaCompact.Table!.Columns.ToList();
        Assert.Contains("area_effective_modifiers", areaCols);
        Assert.Contains("is_opening", areaCols);
        Assert.Contains("area_spring_assignment", areaCols);
        Assert.Contains("floor_auto_mesh", areaCols);
        Assert.Contains("wall_auto_mesh", areaCols);
        Assert.NotNull(areaCompact.Table.Rows[0][areaCols.IndexOf("area_effective_modifiers")]);
        Assert.Equal(false, areaCompact.Table.Rows[0][areaCols.IndexOf("is_opening")]);
        Assert.Equal("SOIL_MAT", areaCompact.Table.Rows[0][areaCols.IndexOf("area_spring_assignment")]);
        Assert.NotNull(areaCompact.Table.Rows[0][areaCols.IndexOf("floor_auto_mesh")]);
        Assert.NotNull(areaCompact.Table.Rows[0][areaCols.IndexOf("wall_auto_mesh")]);

        var point = await inspection.GetObjectDetailsAsync("point", "P1");
        var pointCompact = CompactInspectionTableFactory.FormatObjectDetails([point], 1, ResultDetail.Compact);
        var pointCols = pointCompact.Table!.Columns.ToList();
        Assert.Contains("point_spring_assignment", pointCols);
        Assert.NotNull(pointCompact.Table.Rows[0][pointCols.IndexOf("point_spring_assignment")]);
    }

    [Fact]
    public async Task Sec04_DetailedInspectionFallback_surfaces_warning_when_gateway_throws()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\phase4.edb");

        var inspection = new ModelInspectionService(
            new FakePhase4ModelReader(),
            session,
            stiffnessGateway: new FailingStiffnessGateway());

        var page = await inspection.GetMaterialsDetailedPageAsync(null, 50);
        Assert.NotEmpty(page.Items);
        Assert.All(page.Items, item =>
        {
            Assert.NotNull(item.DetailedInspectionWarning);
            Assert.Contains("ApiCallFailed", item.DetailedInspectionWarning, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DesignResults_And_DesignJob_Support_ShearWall_And_SlabPunching_Truthfully()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\phase4.edb");
        session.StartAnalysis();
        session.CompleteAnalysis();

        var concrete = new RecordingConcreteDesignGateway();
        var resultsService = new DesignResultsService(new FakeDesignGateway(), session, concreteDesignGateway: concrete);
        var presentation = new ResultPresentationService();

        var pierStored = await resultsService.GetShearWallPierSummaryResultAsync();
        var pierPresented = presentation.Present(pierStored, ResultDetail.Compact, null, 25);
        Assert.Equal("shear_wall_pier_design", pierPresented.Kind);
        Assert.True(pierPresented.RequiresEngineerReview);
        Assert.Equal(1, pierPresented.Total);

        var spandrelStored = await resultsService.GetShearWallSpandrelSummaryResultAsync();
        var spandrelPresented = presentation.Present(spandrelStored, ResultDetail.Summary, null, 25);
        Assert.Equal("shear_wall_spandrel_design", spandrelPresented.Kind);
        Assert.Equal(1, spandrelPresented.Total);

        var punchingStored = await resultsService.GetSlabPunchingShearResultAsync();
        var punchingPresented = presentation.Present(punchingStored, ResultDetail.Compact, null, 25);
        Assert.Equal("slab_punching_shear", punchingPresented.Kind);
        Assert.Equal(1, punchingPresented.Total);

        var jobService = new DesignJobService(new FakeDesignGateway(), session, concrete);
        var wallEx = Assert.Throws<EtabsMcpException>(() => jobService.Start("shear_wall"));
        Assert.Contains(DesignCapabilityStatus.NativeOapiUnsupported, wallEx.Message, StringComparison.Ordinal);

        var slabJob = await jobService.StartAndWaitAsync("concrete_slab", waitSeconds: 5);
        Assert.Equal(DesignJobState.Succeeded, slabJob.State);
        Assert.True(slabJob.ResultsAvailable);
        Assert.Contains("RunConcreteSlabDesign", concrete.Calls);
    }

    [Fact]
    public async Task SaveModelInPlace_Preserves_ResultsFresh_While_NewPath_Marks_ResultsStale()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-p4-save-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            var editor = new RecordingModelEditor();
            var service = new ModelEditingService(editor, session, new PathAllowlist([tempDir]));

            await service.CreateModelAsync("kN-m-C");
            var firstPath = Path.Combine(tempDir, "model.edb");
            var firstSave = await service.SaveAsWithDetailsAsync(firstPath);
            Assert.False(firstSave.InPlace);
            Assert.Equal(1, editor.SaveAsCount);

            session.StartAnalysis();
            session.CompleteAnalysis();
            Assert.True(session.Snapshot.ResultsFresh);

            // In-place save via explicit SaveModelInPlaceAsync preserves ResultsFresh
            var inPlace = await service.SaveModelInPlaceAsync();
            Assert.True(inPlace.InPlace);
            Assert.True(inPlace.ResultsFreshPreserved);
            Assert.True(session.Snapshot.ResultsFresh);
            Assert.Equal(1, editor.SaveInPlaceCount);

            // Saving to the SAME bound path via SaveAsWithDetailsAsync also uses in-place save
            var samePathSave = await service.SaveAsWithDetailsAsync(firstPath);
            Assert.True(samePathSave.InPlace);
            Assert.True(samePathSave.ResultsFreshPreserved);
            Assert.True(session.Snapshot.ResultsFresh);
            Assert.Equal(2, editor.SaveInPlaceCount);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class RecordingModelEditor : IEtabsModelEditor
    {
        public int SaveAsCount { get; private set; }
        public int SaveInPlaceCount { get; private set; }
        public Task CreateModelAsync(string units, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double e, double nu, double alpha, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddRectangularFrameSectionAsync(string name, string mat, double d, double w, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddSlabSectionAsync(string name, string mat, double t, string shell, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddWallSectionAsync(string name, string mat, double t, string shell, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> AddPointAsync(string name, double x, double y, double z, CancellationToken ct = default) => Task.FromResult(name);
        public Task<string> AddFrameAsync(string name, string s, string e, string sec, CancellationToken ct = default) => Task.FromResult(name);
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pts, string prop, CancellationToken ct = default) => Task.FromResult(name);
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddPierLabelAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaDiaphragmAsync(string area, string d, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaPierAsync(string area, string p, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaSpandrelAsync(string area, string s, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignRestraintAsync(string pt, IReadOnlyList<bool> dofs, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadPatternAsync(string name, string type, double sw, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddGridSystemAsync(string name, double ox, double oy, double rot, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heights, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddStaticLoadCaseAsync(string name, string pat, double sf, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> sf, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetMassSourceAsync(bool el, bool add, bool lp, IReadOnlyList<string> pats, IReadOnlyList<double> mult, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignPointLoadAsync(string pt, string pat, IReadOnlyList<double> vec, bool rep, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaUniformLoadAsync(string area, string pat, double mag, bool rep, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveAsAsync(string path, CancellationToken ct = default) { SaveAsCount++; return Task.CompletedTask; }
        public Task SaveModelInPlaceAsync(CancellationToken ct = default) { SaveInPlaceCount++; return Task.CompletedTask; }
    }

    private class RecordingStiffnessGateway : IEtabsStiffnessGateway
    {
        public List<string> Calls { get; } = [];
        public Task<FrameStiffnessModifiers> ReadFrameSectionModifiersAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(FrameStiffnessModifiers.Unmodified);
        public Task<FrameStiffnessModifierWriteResult> SetFrameSectionModifiersAsync(string sectionName, FrameStiffnessModifiers m, CancellationToken ct = default) { Calls.Add($"SetFrameSectionModifiers:{sectionName}"); return Task.FromResult(new FrameStiffnessModifierWriteResult(sectionName, "section", m, m, true, [])); }
        public Task<FrameStiffnessModifiers> ReadFrameObjectModifiersAsync(string frameName, CancellationToken ct = default) => Task.FromResult(FrameStiffnessModifiers.Unmodified);
        public Task<FrameStiffnessModifierWriteResult> SetFrameObjectModifiersAsync(string frameName, FrameStiffnessModifiers m, CancellationToken ct = default) { Calls.Add($"SetFrameObjectModifiers:{frameName}"); return Task.FromResult(new FrameStiffnessModifierWriteResult(frameName, "object", m, m, true, [])); }
        public Task<FrameStiffnessModifierDeleteResult> DeleteFrameObjectModifiersAsync(string frameName, CancellationToken ct = default) => Task.FromResult(new FrameStiffnessModifierDeleteResult(frameName, FrameStiffnessModifiers.Unmodified, true));
        public Task<EffectiveFrameStiffnessModifiers> ReadEffectiveFrameModifiersAsync(string frameName, CancellationToken ct = default) => Task.FromResult(new EffectiveFrameStiffnessModifiers(frameName, "B300X600", FrameStiffnessModifiers.Unmodified, FrameStiffnessModifiers.Unmodified, FrameStiffnessModifiers.Unmodified));
        public Task<AreaStiffnessModifiers> ReadAreaSectionModifiersAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(AreaStiffnessModifiers.Unmodified);
        public Task<AreaStiffnessModifierWriteResult> SetAreaSectionModifiersAsync(string sectionName, AreaStiffnessModifiers m, CancellationToken ct = default) { Calls.Add($"SetAreaSectionModifiers:{sectionName}"); return Task.FromResult(new AreaStiffnessModifierWriteResult(sectionName, "section", m, m, true, [])); }
        public Task<AreaStiffnessModifiers> ReadAreaObjectModifiersAsync(string areaName, CancellationToken ct = default) => Task.FromResult(AreaStiffnessModifiers.Unmodified);
        public Task<AreaStiffnessModifierWriteResult> SetAreaObjectModifiersAsync(string areaName, AreaStiffnessModifiers m, CancellationToken ct = default) { Calls.Add($"SetAreaObjectModifiers:{areaName}"); return Task.FromResult(new AreaStiffnessModifierWriteResult(areaName, "object", m, m, true, [])); }
        public Task<AreaStiffnessModifierDeleteResult> DeleteAreaObjectModifiersAsync(string areaName, CancellationToken ct = default) => Task.FromResult(new AreaStiffnessModifierDeleteResult(areaName, AreaStiffnessModifiers.Unmodified, true));
        public Task<EffectiveAreaStiffnessModifiers> ReadEffectiveAreaModifiersAsync(string areaName, CancellationToken ct = default) => Task.FromResult(new EffectiveAreaStiffnessModifiers(areaName, "SLAB200", AreaStiffnessModifiers.Unmodified, AreaStiffnessModifiers.Unmodified, AreaStiffnessModifiers.Unmodified));
        public Task<FrameLocalAxesInfo> ReadFrameLocalAxesAsync(string frameName, CancellationToken ct = default) => Task.FromResult(new FrameLocalAxesInfo(frameName, 0, false, "P1", "P2", null, false, FrameLocalAxesInfo.AdvancedAxesUnsupportedMessage, FrameLocalAxesInfo.CanonicalizationBehaviorMessage));
        public Task<FrameLocalAxesWriteResult> SetFrameLocalAxesAsync(string frameName, double angleDegrees, string? expectedPointI = null, string? expectedPointJ = null, CancellationToken ct = default) { Calls.Add($"SetFrameLocalAxes:{frameName}:{angleDegrees}"); return Task.FromResult(new FrameLocalAxesWriteResult(frameName, angleDegrees, angleDegrees, false, expectedPointI ?? "P1", expectedPointJ ?? "P2", expectedPointI, expectedPointJ, false, true, false, FrameLocalAxesInfo.AdvancedAxesUnsupportedMessage, [])); }
        public virtual Task<MaterialEngineeringProperties> ReadMaterialEngineeringPropertiesAsync(string materialName, CancellationToken ct = default) => Task.FromResult(new MaterialEngineeringProperties(materialName, "Concrete", 0, 28000000, 0.2, 1e-5, 11666667, 24.5, 2.497, ConcreteFc: 35000, IsLightweight: false, FcsFactor: 1.0));
        public Task<MaterialEngineeringWriteResult> WriteMaterialEngineeringPropertiesAsync(MaterialEngineeringWriteRequest req, CancellationToken ct = default) { Calls.Add($"WriteMaterial:{req.Name}"); var p = new MaterialEngineeringProperties(req.Name, req.MaterialType, 0, req.ElasticModulusKnPerM2, req.PoissonRatio, req.ThermalCoeffPerC, 0, req.UnitWeightKnPerM3 ?? 0, req.MassDensityKnS2PerM4 ?? 0); return Task.FromResult(new MaterialEngineeringWriteResult(req.Name, p, p, true, [])); }
    }

    private sealed class FailingStiffnessGateway : RecordingStiffnessGateway
    {
        public override Task<MaterialEngineeringProperties> ReadMaterialEngineeringPropertiesAsync(string materialName, CancellationToken ct = default) =>
            Task.FromException<MaterialEngineeringProperties>(new EtabsMcpException(ErrorCode.ApiCallFailed, "Simulated COM error"));
    }

    private sealed class RecordingFoundationGateway : IEtabsFoundationGateway
    {
        public List<string> Calls { get; } = [];
        public Task<IReadOnlyList<AreaSpringPropertyInfo>> ReadAreaSpringPropertiesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AreaSpringPropertyInfo>>([new AreaSpringPropertyInfo("SOIL_MAT", new(5000, "kN/m3"), new(5000, "kN/m3"), new(20000, "kN/m3"), AreaSpringNonlinearOption.CompressionOnly, 1, null, 0, 0, 0, null, true)]);
        public Task<AreaSpringPropertyInfo> ReadAreaSpringPropertyAsync(string name, CancellationToken ct = default) => Task.FromResult(new AreaSpringPropertyInfo(name, new(5000, "kN/m3"), new(5000, "kN/m3"), new(20000, "kN/m3"), AreaSpringNonlinearOption.CompressionOnly, 1, null, 0, 0, 0, null, true));
        public Task<AreaSpringPropertyInfo> SetAreaSpringPropertyAsync(AreaSpringPropertyRequest req, CancellationToken ct = default) { Calls.Add($"SetAreaSpringProp:{req.Name}"); return ReadAreaSpringPropertyAsync(req.Name, ct); }
        public Task DeleteAreaSpringPropertyAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task<AreaSpringAssignmentInfo> ReadAreaSpringAssignmentAsync(string areaName, CancellationToken ct = default) => Task.FromResult(new AreaSpringAssignmentInfo(areaName, "SOIL_MAT"));
        public Task<AreaSpringAssignmentInfo> SetAreaSpringAssignmentAsync(string areaName, string springPropertyName, CancellationToken ct = default) { Calls.Add($"AssignAreaSpring:{areaName}->{springPropertyName}"); return Task.FromResult(new AreaSpringAssignmentInfo(areaName, springPropertyName)); }
        public Task DeleteAreaSpringAssignmentAsync(string areaName, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<PointSpringPropertyInfo>> ReadPointSpringPropertiesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PointSpringPropertyInfo>>([new PointSpringPropertyInfo("PILE_K", 1, new(10000, "kN/m"), new(10000, "kN/m"), new(50000, "kN/m"), new(0, "kN-m/rad"), new(0, "kN-m/rad"), new(0, "kN-m/rad"), "Global", null, null, 0, 0, null)]);
        public Task<PointSpringPropertyInfo> ReadPointSpringPropertyAsync(string name, CancellationToken ct = default) => Task.FromResult(new PointSpringPropertyInfo(name, 1, new(10000, "kN/m"), new(10000, "kN/m"), new(50000, "kN/m"), new(0, "kN-m/rad"), new(0, "kN-m/rad"), new(0, "kN-m/rad"), "Global", null, null, 0, 0, null));
        public Task<PointSpringPropertyInfo> SetPointSpringPropertyAsync(PointSpringPropertyRequest req, CancellationToken ct = default) { Calls.Add($"SetPointSpringProp:{req.Name}"); return ReadPointSpringPropertyAsync(req.Name, ct); }
        public Task DeletePointSpringPropertyAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task<PointSpringAssignmentInfo> ReadPointSpringAssignmentAsync(string pointName, CancellationToken ct = default) => Task.FromResult(new PointSpringAssignmentInfo(pointName, "PILE_K", null, null, null, null, null, null, false));
        public Task<PointSpringAssignmentInfo> SetPointSpringAssignmentAsync(string pointName, string springPropertyName, CancellationToken ct = default) { Calls.Add($"AssignPointSpring:{pointName}->{springPropertyName}"); return Task.FromResult(new PointSpringAssignmentInfo(pointName, springPropertyName, null, null, null, null, null, null, false)); }
        public Task<PointSpringAssignmentInfo> SetDirectPointSpringAsync(DirectPointSpringRequest req, CancellationToken ct = default) { Calls.Add($"SetDirectPointSpring:{req.PointName}"); return ReadPointSpringAssignmentAsync(req.PointName, ct); }
        public Task DeletePointSpringAssignmentAsync(string pointName, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<FloorAutoMeshOption>> ReadFloorAutoMeshOptionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FloorAutoMeshOption>>([new FloorAutoMeshOption("S1", "CookieCut", 4, 4)]);
        public Task<IReadOnlyList<FloorAutoMeshOption>> SetFloorAutoMeshOptionsAsync(IReadOnlyList<FloorAutoMeshOption> options, CancellationToken ct = default) { Calls.Add($"SetFloorAutoMesh:{options[0].UniqueName}"); return Task.FromResult(options); }
        public Task<IReadOnlyList<WallAutoMeshOption>> ReadWallAutoMeshOptionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WallAutoMeshOption>>([]);
        public Task<IReadOnlyList<WallAutoMeshOption>> SetWallAutoMeshOptionsAsync(IReadOnlyList<WallAutoMeshOption> options, CancellationToken ct = default) => Task.FromResult(options);
        public Task<GlobalFloorAutoMeshSettings> ReadGlobalFloorAutoMeshSettingsAsync(CancellationToken ct = default) => Task.FromResult(new GlobalFloorAutoMeshSettings("General", false, true, 1.25));
        public Task<GlobalFloorAutoMeshSettings> SetGlobalFloorAutoMeshSettingsAsync(GlobalFloorAutoMeshSettings settings, CancellationToken ct = default) { Calls.Add($"SetGlobalFloorAutoMesh:{settings.MeshOption}"); return Task.FromResult(settings); }
        public Task<IReadOnlyList<AreaOpeningInfo>> ReadAreaOpeningsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AreaOpeningInfo>>([new AreaOpeningInfo("OP1", true, "None", [], [], new(1.0, "m2"), true)]);
        public Task<AreaOpeningInfo> ReadAreaOpeningAsync(string areaName, CancellationToken ct = default) => Task.FromResult(new AreaOpeningInfo(areaName, false, "SLAB200", [], [], new(36.0, "m2"), true));
        public Task<AreaOpeningInfo> CreateAreaOpeningByCoordsAsync(CreateOpeningByCoordsRequest req, CancellationToken ct = default) { Calls.Add($"CreateOpeningByCoords:{req.UserName}"); return Task.FromResult(new AreaOpeningInfo(req.UserName, true, "None", [], req.Vertices, new(1.0, "m2"), true)); }
        public Task<AreaOpeningInfo> CreateAreaOpeningByPointsAsync(CreateOpeningByPointsRequest req, CancellationToken ct = default) { Calls.Add($"CreateOpeningByPoints:{req.UserName}"); return Task.FromResult(new AreaOpeningInfo(req.UserName, true, "None", req.PointNames, [], new(1.0, "m2"), true)); }
        public Task<AreaOpeningInfo> SetAreaOpeningAsync(string areaName, bool isOpening, CancellationToken ct = default) { Calls.Add($"SetAreaOpening:{areaName}:{isOpening}"); return Task.FromResult(new AreaOpeningInfo(areaName, isOpening, "None", [], [], new(1.0, "m2"), true)); }
        public Task DeleteAreaOpeningAsync(string areaName, bool allowNonOpeningDelete = false, CancellationToken ct = default) { Calls.Add($"DeleteAreaOpening:{areaName}"); return Task.CompletedTask; }
        public Task<IReadOnlyList<SlabSectionDetails>> ReadSlabSectionDetailsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SlabSectionDetails>>([new SlabSectionDetails("SLAB200", AreaSectionKind.Slab, "Slab", "ShellThin", "CONC35", new(0.2, "m"), 0, null, new AreaStiffnessModifiers(1, 1, 1, 0.25, 0.25, 0.25, 1, 1, 1, 1))]);
        public Task<SlabSectionDetails> ReadSlabSectionDetailAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(new SlabSectionDetails(sectionName, AreaSectionKind.Slab, "Slab", "ShellThin", "CONC35", new(0.2, "m"), 0, null, AreaStiffnessModifiers.Unmodified));
        public Task<IReadOnlyList<WallSectionDetails>> ReadWallSectionDetailsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WallSectionDetails>>([new WallSectionDetails("WALL300", AreaSectionKind.Wall, "Specified", "ShellThin", "CONC35", new(0.3, "m"), 0, null, AreaStiffnessModifiers.Unmodified)]);
        public Task<WallSectionDetails> ReadWallSectionDetailAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(new WallSectionDetails(sectionName, AreaSectionKind.Wall, "Specified", "ShellThin", "CONC35", new(0.3, "m"), 0, null, AreaStiffnessModifiers.Unmodified));
    }

    private sealed class RecordingLoadingAnalysisGateway : IEtabsLoadingAnalysisGateway
    {
        public List<string> Calls { get; } = [];
        public Task<AutoSeismicAsce716Definition> ReadAutoSeismicAsce716Async(string patternName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AutoSeismicAsce716Definition> SetAutoSeismicAsce716Async(AutoSeismicAsce716Definition def, bool useV1 = true, CancellationToken ct = default) { Calls.Add($"SetAutoSeismicAsce716:{def.PatternName}"); return Task.FromResult(def); }
        public Task<AutoSeismicAsce722Definition> ReadAutoSeismicAsce722Async(string patternName, CancellationToken ct = default) => Task.FromResult(new AutoSeismicAsce722Definition(patternName, new AutoSeismicDirections(true, false, false, false, false, false), 0.05, R: 8.0));
        public Task<AutoSeismicAsce722Definition> SetAutoSeismicAsce722Async(AutoSeismicAsce722Definition def, CancellationToken ct = default) { Calls.Add($"SetAutoSeismicAsce722:{def.PatternName}"); return Task.FromResult(def); }
        public Task<IReadOnlyList<string>> ListResponseSpectrumFunctionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["RS_22"]);
        public Task<ResponseSpectrumFunctionCurve> ReadResponseSpectrumFunctionCurveAsync(string functionName, CancellationToken ct = default) => Task.FromResult(new ResponseSpectrumFunctionCurve(functionName, 1, 0, [new ResponseSpectrumPoint(0, 0.32), new ResponseSpectrumPoint(0.2, 0.8)]));
        public Task<UserResponseSpectrumFunctionDefinition> ReadUserResponseSpectrumFunctionAsync(string functionName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<UserResponseSpectrumFunctionDefinition> SetUserResponseSpectrumFunctionAsync(UserResponseSpectrumFunctionDefinition def, CancellationToken ct = default) { Calls.Add($"SetUserRsFunc:{def.Name}"); return Task.FromResult(def); }
        public Task<Asce716ResponseSpectrumFunctionDefinition> ReadAsce716ResponseSpectrumFunctionAsync(string functionName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Asce716ResponseSpectrumFunctionDefinition> SetAsce716ResponseSpectrumFunctionAsync(Asce716ResponseSpectrumFunctionDefinition def, CancellationToken ct = default) { Calls.Add($"SetAsce716RsFunc:{def.Name}"); return Task.FromResult(def); }
        public Task<Asce722ResponseSpectrumFunctionDefinition> ReadAsce722ResponseSpectrumFunctionAsync(string functionName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Asce722ResponseSpectrumFunctionDefinition> SetAsce722ResponseSpectrumFunctionAsync(Asce722ResponseSpectrumFunctionDefinition def, CancellationToken ct = default) { Calls.Add($"SetAsce722RsFunc:{def.Name}"); return Task.FromResult(def); }
        public Task<ResponseSpectrumLoadCaseDefinition> ReadResponseSpectrumLoadCaseAsync(string caseName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ResponseSpectrumLoadCaseDefinition> SetResponseSpectrumLoadCaseAsync(ResponseSpectrumLoadCaseDefinition def, CancellationToken ct = default) { Calls.Add($"SetRsCase:{def.Name}"); return Task.FromResult(def); }
        public Task<StaticLinearLoadCaseDefinition> ReadStaticLinearLoadCaseAsync(string caseName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StaticLinearLoadCaseDefinition> SetStaticLinearLoadCaseAsync(StaticLinearLoadCaseDefinition def, CancellationToken ct = default) { Calls.Add($"SetStaticLinear:{def.Name}"); return Task.FromResult(def); }
        public Task<ModalEigenCaseDefinition> ReadModalEigenCaseAsync(string caseName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModalEigenCaseDefinition> SetModalEigenCaseAsync(ModalEigenCaseDefinition def, CancellationToken ct = default) { Calls.Add($"SetModalEigen:{def.Name}:{def.MaxModes}"); return Task.FromResult(def); }
        public Task<ModalRitzCaseDefinition> ReadModalRitzCaseAsync(string caseName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ModalRitzCaseDefinition> SetModalRitzCaseAsync(ModalRitzCaseDefinition def, CancellationToken ct = default) { Calls.Add($"SetModalRitz:{def.Name}:{def.MaxModes}"); return Task.FromResult(def); }
        public Task<LoadCaseDetails> ReadLoadCaseDetailsAsync(string caseName, CancellationToken ct = default) => Task.FromResult(new LoadCaseDetails(caseName, "Modal", 1, "Other", 0, 0, ModalEigen: new ModalEigenCaseDefinition(caseName, 12, 1)));
        public Task<LoadCombinationDetails> ReadLoadCombinationDetailsAsync(string comboName, CancellationToken ct = default) => Task.FromResult(new LoadCombinationDetails(comboName, "LinearAdd", 0, [new LoadCombinationTerm("LoadCase", "DEAD", 1.2), new LoadCombinationTerm("LoadCase", "LIVE", 1.6)]));
        public Task<IReadOnlyList<LoadCombinationDetails>> ReadAllLoadCombinationDetailsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LoadCombinationDetails>>([new LoadCombinationDetails("ULS1", "LinearAdd", 0, [new LoadCombinationTerm("LoadCase", "DEAD", 1.2), new LoadCombinationTerm("LoadCase", "LIVE", 1.6)])]);
        public Task<IReadOnlyList<FrameDistributedLoadItem>> ReadFrameDistributedLoadsAsync(string frameName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FrameDistributedLoadItem>>([new FrameDistributedLoadItem(frameName, "SDL", 1, "ForcePerLength", "Global", 10, 0, 1, 0, 6, 12.5, 12.5, "kN/m")]);
        public Task<IReadOnlyList<FrameDistributedLoadItem>> SetFrameDistributedLoadAsync(FrameDistributedLoadAssignment a, CancellationToken ct = default) { Calls.Add($"SetFrameDistLoad:{a.FrameName}:{a.LoadPattern}"); return ReadFrameDistributedLoadsAsync(a.FrameName, ct); }
        public Task DeleteFrameDistributedLoadAsync(string frameName, string loadPattern, CancellationToken ct = default) => Task.CompletedTask;
        public Task<GlobalPDeltaOptions> ReadGlobalPDeltaOptionsAsync(CancellationToken ct = default) => Task.FromResult(new GlobalPDeltaOptions("IterativeBasedOnLoads", [new PDeltaLoadEntry("SDL", 1.2)]));
        public Task<GlobalPDeltaOptions> SetGlobalPDeltaOptionsAsync(GlobalPDeltaOptions opts, CancellationToken ct = default) { Calls.Add($"SetPDelta:{opts.Method}"); return Task.FromResult(opts); }
        public Task<StaticNonlinearGeometricNonlinearity> ReadStaticNonlinearGeometricNonlinearityAsync(string caseName, CancellationToken ct = default) => Task.FromResult(new StaticNonlinearGeometricNonlinearity(caseName, 1, "P-Delta"));
        public Task<StaticNonlinearGeometricNonlinearity> SetStaticNonlinearGeometricNonlinearityAsync(string caseName, int code, CancellationToken ct = default) => Task.FromResult(new StaticNonlinearGeometricNonlinearity(caseName, code, "P-Delta"));
    }

    private sealed class RecordingConcreteDesignGateway : IEtabsConcreteDesignGateway
    {
        public List<string> Calls { get; } = [];
        public Task<IReadOnlyList<RebarBarDefinition>> ReadAvailableRebarSizesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RebarBarDefinition>>([new RebarBarDefinition("20", new(0.000314, "m2"), new(0.02, "m"))]);
        public Task<ConcreteBeamRebarReadback> SetConcreteBeamRebarAsync(ConcreteBeamRebarDefinition def, CancellationToken ct = default) { Calls.Add($"SetBeamRebar:{def.SectionName}"); return ReadConcreteBeamRebarAsync(def.SectionName, ct); }
        public Task<ConcreteBeamRebarReadback> ReadConcreteBeamRebarAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(new ConcreteBeamRebarReadback(sectionName, "REBAR420", "REBAR420", new(0.04, "m"), new(0.04, "m"), new(0, "m2"), new(0, "m2"), new(0, "m2"), new(0, "m2"), ConcreteRebarDesignType.Beam));
        public Task<ConcreteColumnRebarReadback> SetConcreteColumnRebarAsync(ConcreteColumnRebarDefinition def, CancellationToken ct = default) { Calls.Add($"SetColumnRebar:{def.SectionName}"); return ReadConcreteColumnRebarAsync(def.SectionName, ct); }
        public Task<ConcreteColumnRebarReadback> ReadConcreteColumnRebarAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(new ConcreteColumnRebarReadback(sectionName, "REBAR420", "REBAR420", ColumnRebarPattern.Rectangular, ColumnConfinementType.Ties, new(0.04, "m"), 0, 4, 4, "20", "10", new(0.15, "m"), 2, 2, true, ConcreteRebarDesignType.Column));
        public Task<ConcreteRebarDesignType> ReadSectionRebarTypeAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(ConcreteRebarDesignType.Beam);
        public Task<FrameDesignClassificationInfo> ReadFrameDesignClassificationAsync(string frameName, CancellationToken ct = default) => Task.FromResult(new FrameDesignClassificationInfo(frameName, "B300X600", "Beam", 2, "ConcreteFrame", ConcreteRebarDesignType.Beam));
        public Task<FrameDesignClassificationInfo> SetFrameDesignProcedureAsync(string frameName, FrameDesignProcedure proc, CancellationToken ct = default) => ReadFrameDesignClassificationAsync(frameName, ct);
        public Task<ConcreteDesignCodeInfo> ReadDesignCodeAsync(ConcreteDesignDomain domain, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignCodeInfo(domain.ToString(), "ACI 318-19"));
        public Task<ConcreteDesignCodeInfo> SetDesignCodeAsync(ConcreteDesignDomain domain, string codeName, CancellationToken ct = default) { Calls.Add($"SetDesignCode:{domain}:{codeName}"); return Task.FromResult(new ConcreteDesignCodeInfo(domain.ToString(), codeName)); }
        public Task<DesignStrengthComboSelection> ReadDesignStrengthCombosAsync(ConcreteDesignDomain domain, CancellationToken ct = default) => Task.FromResult(new DesignStrengthComboSelection(domain.ToString(), ["ULS1"], "OAPI"));
        public Task SetDesignStrengthComboAsync(ConcreteDesignDomain domain, string comboName, bool selected, CancellationToken ct = default) { Calls.Add($"SetDesignCombo:{domain}:{comboName}:{selected}"); return Task.CompletedTask; }
        public Task<ConcreteDesignOverwriteInfo> ReadConcreteDesignOverwriteAsync(string frameName, int item, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignOverwriteInfo(frameName, "ACI 318-19", item, 2.0, false));
        public Task<ConcreteDesignOverwriteInfo> SetConcreteDesignOverwriteAsync(string frameName, int item, double value, CancellationToken ct = default) { Calls.Add($"SetOverwrite:{frameName}:{item}:{value}"); return Task.FromResult(new ConcreteDesignOverwriteInfo(frameName, "ACI 318-19", item, value, false)); }
        public Task<ConcreteDesignPreferenceInfo> ReadConcreteDesignPreferenceAsync(int item, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignPreferenceInfo("ACI 318-19", item, 0.9));
        public Task<ConcreteDesignPreferenceInfo> SetConcreteDesignPreferenceAsync(int item, double value, CancellationToken ct = default) => Task.FromResult(new ConcreteDesignPreferenceInfo("ACI 318-19", item, value));
        public Task<IReadOnlyList<DetailedFrameSectionInfo>> ReadDetailedFrameSectionsAsync(string? filter = null, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DetailedFrameSectionInfo>>([new DetailedFrameSectionInfo("B300X600", "ConcreteRectangular", "CONC35", new(0.6, "m"), new(0.3, "m"), null, null, new(0.18, "m2"), new(0.15, "m2"), new(0.15, "m2"), new(0.003, "m4"), new(0.00135, "m4"), new(0.0054, "m4"), ConcreteRebarDesignType.Beam, null, new FrameSectionStiffnessModifiers(1, 1, 1, 0.01, 0.35, 0.35, 1, 1))]);
        public Task<DetailedFrameSectionInfo> ReadDetailedFrameSectionAsync(string sectionName, CancellationToken ct = default) => Task.FromResult(new DetailedFrameSectionInfo(sectionName, "ConcreteRectangular", "CONC35", new(0.6, "m"), new(0.3, "m"), null, null, new(0.18, "m2"), new(0.15, "m2"), new(0.15, "m2"), new(0.003, "m4"), new(0.00135, "m4"), new(0.0054, "m4"), ConcreteRebarDesignType.Beam, null, new FrameSectionStiffnessModifiers(1, 1, 1, 0.01, 0.35, 0.35, 1, 1)));
        public Task<DesignCapabilityStatusResult> RunShearWallDesignAsync(CancellationToken ct = default) => Task.FromResult(new DesignCapabilityStatusResult("shear_wall_design", false, DesignCapabilityStatus.NativeOapiUnsupported, "Unsupported"));
        public Task<IReadOnlyList<ShearWallPierDesignSummary>> ReadShearWallPierSummaryAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ShearWallPierDesignSummary>>([new ShearWallPierDesignSummary("Story1", "P1", "Bottom", "Uniform Reinforcing", "Rectangular", "16", "20", new(0.15, "m"), 1.2, 1.2, 0.78, "Leg1", new(0.001, "m2"), new(0.001, "m2"), new(0.0008, "m2/m"), new(10000, "kN/m2"), new(10000, "kN/m2"), new(20000, "kN/m2"), new(20000, "kN/m2"), null, null)]);
        public Task<IReadOnlyList<ShearWallSpandrelDesignSummary>> ReadShearWallSpandrelSummaryAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ShearWallSpandrelDesignSummary>>([new ShearWallSpandrelDesignSummary("Story1", "S1", "Left", new(0.0012, "m2"), 0.01, "ULS1", new(150, "kN-m"), new(0.001, "m2"), 0.008, "ULS1", new(120, "kN-m"), new(0.0005, "m2/m"), new(0.0004, "m2/m"), "ULS1", new(200, "kN"), new(0, "m2"), "ULS1", new(0, "kN"), null, null)]);
        public Task RunConcreteSlabDesignAsync(CancellationToken ct = default) { Calls.Add("RunConcreteSlabDesign"); return Task.CompletedTask; }
        public Task<SlabPunchingShearReport> ReadSlabPunchingShearAsync(string groupName = "", CancellationToken ct = default) => Task.FromResult(new SlabPunchingShearReport("Concrete Slab Design - Punching Shear Data", true, [new SlabPunchingShearResult("Story1", "P1", new(0, "m"), new(0, "m"), "None", "OK", 0.65, 0, 0, "ULS1", new(1200, "kN/m2"), new(1850, "kN/m2"), new(0.17, "m"), new(2.4, "m"), "Interior")]));
    }

    private sealed class FakePhase4ModelReader : IEtabsModelReader
    {
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken ct = default) =>
            Task.FromResult(new ModelInspectionSnapshot(
                new ModelFileInfo(@"C:\Models\phase4.edb", false, 2048, DateTimeOffset.UtcNow, "sha"),
                new PresentUnitSystem("kN", "m", "C"),
                [new StoryInfo("Story1", new Quantity(3.5, EngineeringUnit.Meter), new Quantity(3.5, EngineeringUnit.Meter), true, null)],
                new ModelObjectCounts(1, 2, 1, 1),
                [new PointInfo("P1", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter))],
                [],
                [new FrameInfo("B1", "P1", "P2", "B300X600", null)],
                [new FrameSectionInfo("B300X600", "ConcreteRectangular")],
                [new LoadPatternInfo("EQX", "Quake", AutoLateral: new AutoLateralInfo("Seismic", "ASCE 7-22"))],
                Materials: [new NamedTypeInfo("CONC35", "Concrete")],
                LoadCases: [new NamedTypeInfo("MODAL", "Modal")],
                LoadCombinations: [new NamedTypeInfo("ULS1", "LinearAdd")],
                Areas: [new AreaInfo("S1", ["P2", "P3", "P4", "P5"], "SLAB200", "F1", "Story1")],
                ObjectDetails:
                [
                    new ObjectDetailsInfo("frame", "B1", "B1", "Story1", [0], false, null, null, null, [1, 1, 1, 1, 1, 1, 1, 1], null, null),
                    new ObjectDetailsInfo("area", "S1", "F1", "Story1", [0], false, "D1", null, null, [1, 1, 1, 1, 1, 1, 1, 1, 1, 1], null, null),
                    new ObjectDetailsInfo("point", "P1", "1", "Base", [0], false, null, null, null, [], null, null)
                ]));
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }
}
