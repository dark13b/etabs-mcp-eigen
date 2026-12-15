using System.Text;
using System.Text.Json;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.UnitTests;

public sealed class Phase6PerformanceOptimizationTests
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    [Fact]
    public void Grid_systems_compact_and_summary_never_exceed_budget_for_large_grid()
    {
        var xLines = Enumerable.Range(1, 500)
            .Select(i => new GridLineInfo($"X{i}", "X (Cartesian)", new Quantity(i * 3.0, EngineeringUnit.Meter), null, null, null, null, "End", true))
            .ToArray();
        var yLines = Enumerable.Range(1, 500)
            .Select(i => new GridLineInfo($"Y{i}", "Y (Cartesian)", new Quantity(i * 3.0, EngineeringUnit.Meter), null, null, null, null, "Start", true))
            .ToArray();
        var sys = new GridSystemInfo("G1", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), 0, xLines, yLines, [], new Quantity(1.25, EngineeringUnit.Meter));

        var rawBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(sys, JsonOptions));
        Assert.True(rawBytes > 95_000, $"Expected raw large grid > 95 KB, got {rawBytes}");

        var summary = CompactInspectionTableFactory.FormatGridSystems([sys], null, 100, "rev1", ResultDetail.Summary);
        var summaryBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(summary, JsonOptions));
        Assert.True(summaryBytes < 1_024, $"Expected summary < 1 KB, got {summaryBytes}");

        var compactPage1 = CompactInspectionTableFactory.FormatGridSystems([sys], null, 100, "rev1", ResultDetail.Compact);
        var compactBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(compactPage1, JsonOptions));
        Assert.Equal(1000, compactPage1.TotalCount);
        Assert.Equal(100, compactPage1.ReturnedCount);
        Assert.True(compactPage1.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(compactPage1.NextCursor));
        Assert.True(compactBytes < 16_000, $"Expected compact page < 16 KB, got {compactBytes}");

        var compactPage2 = CompactInspectionTableFactory.FormatGridSystems([sys], compactPage1.NextCursor, 100, "rev1", ResultDetail.Compact);
        Assert.Equal(100, compactPage2.ReturnedCount);
        Assert.Equal("X101", compactPage2.Table!.Rows[0][2]);

        var countOnly = CompactInspectionTableFactory.FormatGridSystems([sys], null, 100, "rev1", ResultDetail.Compact, countOnly: true);
        Assert.Equal(1, countOnly.TotalCount);
        Assert.Equal(0, countOnly.ReturnedCount);
    }

    [Fact]
    public void Concrete_design_overwrites_compact_preserves_provenance_and_slashes_payload()
    {
        var reports = Enumerable.Range(1, 200).Select(i =>
        {
            var items = Enumerable.Range(1, 15).Select(item =>
            {
                if (i == 1 && item == 1)
                {
                    return new ConcreteDesignOverwriteItemInfo($"F{i}", "ACI 318-19", item, "framing_type", "Framing Type", "ExplicitOverwrite", false, 2.0, 2.0, "Sway Intermediate");
                }

                if (i == 2 && item == 15)
                {
                    return new ConcreteDesignOverwriteItemInfo($"F{i}", "ACI 318-19", item, "unsupported_item", "Unsupported", "NativeOapiUnsupported", true, null, null, null);
                }

                return new ConcreteDesignOverwriteItemInfo($"F{i}", "ACI 318-19", item, $"item_{item}", $"Item {item}", "ProgramDetermined", true, null, 0.0, "Program Determined");
            }).ToArray();

            return new ConcreteDesignFrameOverwritesReport($"F{i}", "ACI 318-19", "ACI318_19", items);
        }).ToArray();

        var full = CompactInspectionTableFactory.FormatConcreteDesignOverwrites(reports, 200, ResultDetail.Full);
        var compact = CompactInspectionTableFactory.FormatConcreteDesignOverwrites(reports, 200, ResultDetail.Compact);
        var summary = CompactInspectionTableFactory.FormatConcreteDesignOverwrites(reports, 200, ResultDetail.Summary);

        var fullBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(full, JsonOptions));
        var compactBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(compact, JsonOptions));
        var summaryBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(summary, JsonOptions));

        Assert.True(compactBytes < fullBytes * 0.15, $"Expected >85% reduction in compact overwrites ({compactBytes} vs {fullBytes})");
        Assert.True(summaryBytes < 2_048, $"Expected tiny summary ({summaryBytes} bytes)");

        var compactJson = JsonSerializer.Serialize(compact, JsonOptions);
        Assert.Contains("framing_type", compactJson);
        Assert.Contains("default_program_determined", compactJson);
        Assert.Contains("unsupported_item", compactJson);
    }

    [Fact]
    public void Bulk_frames_detailed_preserves_explicit_vs_inherited_vs_default_provenance()
    {
        var unity = FrameStiffnessModifiers.FromOapiArray([1, 1, 1, 1, 1, 1, 1, 1]);
        var crackedBeam = FrameStiffnessModifiers.FromOapiArray([1, 1, 1, 1, 0.35, 0.35, 1, 1]);
        var explicitCol = FrameStiffnessModifiers.FromOapiArray([1, 1, 1, 1, 0.70, 0.70, 1, 1]);

        var fDefault = new ObjectDetailsInfo("frame", "F1", "B1", "Story1", [0], false, null, null, null, [1, 1, 1, 1, 1, 1, 1, 1], null, null,
            FrameEffectiveModifiers: new EffectiveFrameStiffnessModifiers("F1", "B300x500", unity, unity, unity));
        var fInherited = new ObjectDetailsInfo("frame", "F2", "B2", "Story1", [0], false, null, null, null, [1, 1, 1, 1, 1, 1, 1, 1], null, null,
            FrameEffectiveModifiers: new EffectiveFrameStiffnessModifiers("F2", "B300x500_CR", crackedBeam, unity, crackedBeam));
        var fExplicit = new ObjectDetailsInfo("frame", "F3", "C1", "Story1", [90], false, null, null, null, [1, 1, 1, 1, 0.70, 0.70, 1, 1],
            new FrameReleaseInfo([false, false, false, false, true, true], [false, false, false, false, false, false], [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0]),
            null,
            FrameEffectiveModifiers: new EffectiveFrameStiffnessModifiers("F3", "C500x500", unity, explicitCol, explicitCol));

        var compact = CompactInspectionTableFactory.FormatBulkObjectDetails("frames_detailed", [fDefault, fInherited, fExplicit], 3, ResultDetail.Compact);
        Assert.NotNull(compact.Table);
        var provCol = Array.IndexOf(compact.Table!.Columns.ToArray(), "modifier_provenance");
        Assert.Equal("default", compact.Table.Rows[0][provCol]);
        Assert.Equal("inherited", compact.Table.Rows[1][provCol]);
        Assert.Equal("explicit", compact.Table.Rows[2][provCol]);

        var summary = CompactInspectionTableFactory.FormatBulkObjectDetails("frames_detailed", [fDefault, fInherited, fExplicit], 3, ResultDetail.Summary);
        var summaryJson = JsonSerializer.Serialize(summary, JsonOptions);
        Assert.Contains("\"non_default_modifiers_count\":2", summaryJson);
        Assert.Contains("\"non_zero_local_axes_count\":1", summaryJson);
        Assert.Contains("\"released_ends_count\":1", summaryJson);
    }

    [Fact]
    public async Task Batch_authoring_coalesces_bulk_runs_and_expands_grouped_assignments_with_partial_failure_attribution()
    {
        var editor = new RecordingBulkEditor();
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C");

        var ops = new[]
        {
            BatchModelOperation.AddPoint("P1", 0, 0, 0),
            BatchModelOperation.AddPoint("P2", 5, 0, 0),
            BatchModelOperation.AddPoint("P3", 10, 0, 0),
            // Grouped singular assign_restraint with Names list -> expands to 3 restraints -> coalesces to 1 bulk call
            new BatchModelOperation("assign_restraint", Names: ["P1", "P2", "P3"], Flags: [true, true, true, true, true, true])
        };

        var result = await service.ExecuteBatchAsync(ops, ResultDetail.Summary);
        Assert.Equal(BatchExecutionStatus.Complete, result.Status);
        Assert.Equal(6, result.AppliedCount);
        Assert.Equal(1, editor.BulkPointBatches);
        Assert.Equal(1, editor.BulkRestraintBatches);
        Assert.Equal(0, editor.SinglePointCalls);
        Assert.Equal(0, editor.SingleRestraintCalls);

        // Verify partial failure attribution inside a bulk run
        editor.FailOnPointName = "P5";
        var partialOps = new[]
        {
            BatchModelOperation.AddPoint("P4", 0, 5, 0),
            BatchModelOperation.AddPoint("P5", 5, 5, 0),
            BatchModelOperation.AddPoint("P6", 10, 5, 0),
        };
        var partialResult = await service.ExecuteBatchAsync(partialOps, ResultDetail.Full);
        Assert.Equal(BatchExecutionStatus.PartialMutation, partialResult.Status);
        Assert.Equal(1, partialResult.AppliedCount);
        Assert.Equal(1, partialResult.FailedStepIndex);
        Assert.Equal(1, partialResult.FailedExecutionIndex);
    }

    private sealed class RecordingBulkEditor : IEtabsModelEditor
    {
        public int BulkPointBatches { get; private set; }
        public int BulkRestraintBatches { get; private set; }
        public int SinglePointCalls { get; private set; }
        public int SingleRestraintCalls { get; private set; }
        public string? FailOnPointName { get; set; }

        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) { SinglePointCalls++; return Task.FromResult(name); }
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) => Task.FromResult(name);
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) => Task.FromResult(name);
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) { SingleRestraintCalls++; return Task.CompletedTask; }
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<string>> AddPointsBatchAsync(
            IReadOnlyList<(string Name, double XMeters, double YMeters, double ZMeters)> points,
            CancellationToken cancellationToken = default)
        {
            BulkPointBatches++;
            var created = new List<string>(points.Count);
            for (var i = 0; i < points.Count; i++)
            {
                if (string.Equals(points[i].Name, FailOnPointName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BatchPartialMutationException(i, created, new EtabsMcpException(ErrorCode.ApiCallFailed, "Simulated COM failure"));
                }

                created.Add(points[i].Name);
            }

            return Task.FromResult<IReadOnlyList<string>>(created);
        }

        public Task AssignRestraintsBatchAsync(
            IReadOnlyList<(string PointName, IReadOnlyList<bool> DegreesOfFreedom)> restraints,
            CancellationToken cancellationToken = default)
        {
            BulkRestraintBatches++;
            return Task.CompletedTask;
        }
    }
}
