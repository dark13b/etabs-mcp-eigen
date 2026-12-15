using System.Text;
using System.Text.Json;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class Wave18BatchOptimizationTests
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    [Fact]
    public async Task Declarative_multistory_building_batch_matches_atomic_expansion_deterministically()
    {
        // 3-story, 3x2 bay RC building (4x3x4 = 48 points, 36 cols, 27 beam_x, 24 beam_y, 18 slabs, 12 restraints, 18 diaphragms, 18 area loads)
        double[] xs = [0, 6, 12, 18];
        double[] ys = [0, 6, 12];
        double[] zs = [0, 3.5, 7.0, 10.5];

        var declarativeOps = new List<BatchModelOperation>
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddFrameSection("C400x400", "C30", 0.4, 0.4),
            BatchModelOperation.AddFrameSection("B300x500", "C30", 0.5, 0.3),
            BatchModelOperation.AddSlabSection("S200", "C30", 0.2, "ShellThin"),
            BatchModelOperation.AddDiaphragm("D_RIGID", false),
            BatchModelOperation.AddStories(["Story1", "Story2", "Story3"], [3.5, 3.5, 3.5]),
            BatchModelOperation.AddPointGrid("P", xs, ys, zs),
            BatchModelOperation.AddFrameGrid("COL", "column", "P", "C400x400", 4, 3, 0, 3),
            BatchModelOperation.AddFrameGrid("BX", "beam_x", "P", "B300x500", 4, 3, 1, 3),
            BatchModelOperation.AddFrameGrid("BY", "beam_y", "P", "B300x500", 4, 3, 1, 3),
            BatchModelOperation.AddAreaGrid("S", "P", "S200", 4, 3, 1, 3),
            BatchModelOperation.AssignRestraintsGrid("P", 4, 3, 0, 0, [true, true, true, true, true, true]),
            BatchModelOperation.AssignDiaphragmsGrid("S", 4, 3, 1, 3, "D_RIGID"),
            BatchModelOperation.AddLoadPattern("DEAD", "Dead", 1.0),
            BatchModelOperation.AddLoadPattern("LIVE", "Live", 0.0),
            BatchModelOperation.AddLoadCase("DL", "DEAD", 1.0),
            BatchModelOperation.AddLoadCase("LL", "LIVE", 1.0),
            BatchModelOperation.AddLoadCombo("ULS", 0, ["DL", "LL"], [1.2, 1.6]),
            BatchModelOperation.AssignAreaLoadsGrid("S", 4, 3, 1, 3, "LIVE", [2.5]),
            BatchModelOperation.SetMassSource(true, false, true, ["DEAD", "LIVE"], [1.0, 0.25])
        };

        var declEditor = new RecordingEditor();
        var declSession = ConnectedSession();
        var declService = new ModelEditingService(declEditor, declSession, new PathAllowlist([@"C:\Models"]));
        await declService.CreateModelAsync("kN-m-C");

        var summaryResult = await declService.ExecuteBatchAsync(declarativeOps);

        Assert.Equal(BatchExecutionStatus.Complete, summaryResult.Status);
        Assert.Equal(20, summaryResult.RequestedCount);
        Assert.Equal(213, summaryResult.ExpandedCount);
        Assert.Equal(213, summaryResult.AppliedCount);
        Assert.Null(summaryResult.AppliedSteps);
        Assert.True(summaryResult.AppliedStepsOmitted);
        Assert.NotNull(summaryResult.CountsByOp);
        Assert.Equal(48, summaryResult.CountsByOp["add_point"]);
        Assert.Equal(87, summaryResult.CountsByOp["add_frame"]); // 36 + 27 + 24
        Assert.Equal(18, summaryResult.CountsByOp["add_area"]);
        Assert.Equal(12, summaryResult.CountsByOp["assign_restraint"]);
        Assert.Equal(18, summaryResult.CountsByOp["assign_diaphragm"]);
        Assert.Equal(18, summaryResult.CountsByOp["assign_area_load"]);

        // Re-run with ResultDetail.Full and compare output sizes
        var fullEditor = new RecordingEditor();
        var fullSession = ConnectedSession();
        var fullService = new ModelEditingService(fullEditor, fullSession, new PathAllowlist([@"C:\Models"]));
        await fullService.CreateModelAsync("kN-m-C");
        var fullResult = await fullService.ExecuteBatchAsync(declarativeOps, ResultDetail.Full);

        Assert.Equal(declEditor.Calls, fullEditor.Calls);
        Assert.NotNull(fullResult.AppliedSteps);
        Assert.Equal(213, fullResult.AppliedSteps.Count);

        var summaryBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(summaryResult, JsonOptions));
        var fullBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(fullResult, JsonOptions));
        Assert.True(summaryBytes < fullBytes * 0.20, $"Expected >80% response reduction: summary={summaryBytes}B, full={fullBytes}B");
    }

    [Fact]
    public async Task Compact_detail_returns_grouped_created_names_and_always_surfaces_remapped_names()
    {
        var editor = new RecordingEditor { RemapPrefix = "ETABS_" };
        var session = ConnectedSession();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddFrameSection("C400", "C30", 0.4, 0.4),
            BatchModelOperation.AddPointGrid("P", [0, 5], [0], [0, 3]),
            BatchModelOperation.AddFrames("BR", "C400", ["P_0_0_0", "P_1_0_1"])
        };

        var compact = await service.ExecuteBatchAsync(ops, ResultDetail.Compact);

        Assert.Equal(BatchExecutionStatus.Complete, compact.Status);
        Assert.Null(compact.AppliedSteps);
        Assert.True(compact.AppliedStepsOmitted);
        Assert.NotNull(compact.CreatedNamesByOp);
        Assert.Equal(4, compact.CreatedNamesByOp["add_point"].Count);
        Assert.Single(compact.CreatedNamesByOp["add_frame"]);
        Assert.NotNull(compact.RemappedNames);
        Assert.Equal("ETABS_P_0_0_0", compact.RemappedNames["P_0_0_0"]);
        Assert.Equal("ETABS_BR_0", compact.RemappedNames["BR_0"]);
    }

    [Fact]
    public async Task Declarative_primitives_reject_invalid_params_and_overflow_before_any_COM_mutation()
    {
        var editor = new RecordingEditor();
        var session = ConnectedSession();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");
        var callsBefore = editor.Calls.Count;

        var invalidOps = new[]
        {
            BatchModelOperation.AddPointGrid("P", [0, 5, 5], [0], [0]), // duplicate X coord
            BatchModelOperation.AddFrameGrid("C", "diagonal_guess", "P", "SEC1", 2, 2, 0, 1), // invalid orientation
            BatchModelOperation.AddFrameGrid("C2", "column", "P", "SEC1", 2, 2, 1, 1), // zEnd <= zStart
            BatchModelOperation.AddAreaGrid("S", "P", "SLAB1", 1, 2, 1, 1), // nx < 2
            new BatchModelOperation("assign_restraints", Target: "P", Names: ["P_0_0_0"], Flags: [true, true, true, true, true, true], Grid: [2, 2, 0, 0]), // both names and grid
            BatchModelOperation.AddFrames("F", "SEC1", ["P_0_0_0"]) // odd number of endpoints
        };

        var result = await service.ExecuteBatchAsync(invalidOps);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(callsBefore, editor.Calls.Count);
        Assert.NotNull(result.ValidationErrors);
        Assert.Equal(6, result.ValidationErrors.Count);
    }

    [Fact]
    public async Task Declarative_expansion_enforces_max_expanded_operations_before_any_COM_mutation()
    {
        var editor = new RecordingEditor();
        var session = ConnectedSession();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");
        var callsBefore = editor.Calls.Count;

        var xs = Enumerable.Range(0, 20).Select(i => (double)i * 5).ToArray();
        var ys = Enumerable.Range(0, 20).Select(i => (double)i * 5).ToArray();
        var zs = Enumerable.Range(0, 6).Select(i => (double)i * 3.5).ToArray(); // 20*20*6 = 2400 > 2000

        var result = await service.ExecuteBatchAsync([BatchModelOperation.AddPointGrid("P", xs, ys, zs)]);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(callsBefore, editor.Calls.Count);
        Assert.NotNull(result.ValidationErrors);
        Assert.Contains(result.ValidationErrors, e => e.Message.Contains("2000", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Partial_mutation_during_expanded_batch_never_hides_applied_steps()
    {
        var editor = new RecordingEditor { FailOnCall = "frame:COL_1_0_0" };
        var session = ConnectedSession();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddFrameSection("C400", "C30", 0.4, 0.4),
            BatchModelOperation.AddPointGrid("P", [0, 6], [0], [0, 3.5]),
            BatchModelOperation.AddFrameGrid("COL", "column", "P", "C400", 2, 1, 0, 1)
        };

        // Even with default ResultDetail.Summary, PartialMutation MUST include AppliedSteps.
        var result = await service.ExecuteBatchAsync(ops, ResultDetail.Summary);

        Assert.Equal(BatchExecutionStatus.PartialMutation, result.Status);
        Assert.Equal(4, result.RequestedCount);
        Assert.Equal(8, result.ExpandedCount);
        Assert.Equal(7, result.AppliedCount);
        Assert.Equal(3, result.FailedStepIndex); // original declarative op index 3
        Assert.Equal("add_frame", result.FailedOp);
        Assert.NotNull(result.AppliedSteps);
        Assert.Equal(7, result.AppliedSteps.Count);
    }

    [Fact]
    public async Task Batch_supports_grid_system_and_pier_spandrel_labels()
    {
        var editor = new RecordingEditor();
        var session = ConnectedSession();
        var service = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5),
            BatchModelOperation.AddWallSection("W250", "C30", 0.25, "ShellThin"),
            BatchModelOperation.AddGridSystem("G1", 0, 0, 0),
            BatchModelOperation.AddPierLabel("P1"),
            BatchModelOperation.AddSpandrelLabel("SP1", true),
            BatchModelOperation.AddPointGrid("PT", [0, 4], [0], [0, 3]),
            BatchModelOperation.AddArea("W1", ["PT_0_0_0", "PT_1_0_0", "PT_1_0_1", "PT_0_0_1"], "W250"),
            BatchModelOperation.AssignPierLabel("W1", "P1"),
            BatchModelOperation.AssignSpandrelLabel("W1", "SP1")
        };

        var result = await service.ExecuteBatchAsync(ops);
        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Equal(12, result.AppliedCount);
        Assert.Contains("grid:G1", editor.Calls);
        Assert.Contains("pier:P1", editor.Calls);
        Assert.Contains("spandrel:SP1", editor.Calls);
        Assert.Contains("assign_pier:W1->P1", editor.Calls);
        Assert.Contains("assign_spandrel:W1->SP1", editor.Calls);
    }

    private static SessionStateMachine ConnectedSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        return session;
    }

    private sealed class RecordingEditor : IEtabsModelEditor
    {
        public List<string> Calls { get; } = [];
        public string? FailOnCall { get; init; }
        public string? RemapPrefix { get; init; }

        private void Record(string tag)
        {
            if (string.Equals(FailOnCall, tag, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Simulated COM failure at {tag}");
            }

            Calls.Add(tag);
        }

        private string MaybeRemap(string name) => string.IsNullOrEmpty(RemapPrefix) ? name : RemapPrefix + name;

        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) { Record($"create:{units}"); return Task.CompletedTask; }
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulusKnPerM2, double poissonRatio, double thermalCoefficientPerC, CancellationToken cancellationToken = default) { Record($"material:{name}"); return Task.CompletedTask; }
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) { Record($"frame_section:{name}"); return Task.CompletedTask; }
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { Record($"slab_section:{name}"); return Task.CompletedTask; }
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { Record($"wall_section:{name}"); return Task.CompletedTask; }
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) { Record($"point:{name}"); return Task.FromResult(MaybeRemap(name)); }
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) { Record($"frame:{name}"); return Task.FromResult(MaybeRemap(name)); }
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) { Record($"area:{name}"); return Task.FromResult(MaybeRemap(name)); }
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) { Record($"diaphragm:{name}"); return Task.CompletedTask; }
        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) { Record($"pier:{name}"); return Task.CompletedTask; }
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) { Record($"spandrel:{name}"); return Task.CompletedTask; }
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) { Record($"assign_diaphragm:{areaName}->{diaphragmName}"); return Task.CompletedTask; }
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) { Record($"assign_pier:{areaName}->{pierName}"); return Task.CompletedTask; }
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) { Record($"assign_spandrel:{areaName}->{spandrelName}"); return Task.CompletedTask; }
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) { Record($"restraint:{pointName}"); return Task.CompletedTask; }
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) { Record($"load_pattern:{name}"); return Task.CompletedTask; }
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) { Record($"grid:{name}"); return Task.CompletedTask; }
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) { Record($"stories:{string.Join(",", names)}"); return Task.CompletedTask; }
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) { Record($"load_case:{name}"); return Task.CompletedTask; }
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) { Record($"load_combo:{name}"); return Task.CompletedTask; }
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) { Record("mass_source"); return Task.CompletedTask; }
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) { Record($"point_load:{pointName}"); return Task.CompletedTask; }
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) { Record($"area_load:{areaName}"); return Task.CompletedTask; }
        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) { Record($"save:{path}"); return Task.CompletedTask; }
    }
}
