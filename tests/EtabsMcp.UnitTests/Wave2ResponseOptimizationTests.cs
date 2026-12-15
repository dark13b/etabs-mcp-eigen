using System.Text;
using System.Text.Json;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.UnitTests;

public sealed class Wave2ResponseOptimizationTests
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    [Fact]
    public void Compact_points_100_items_reduces_bytes_significantly_and_preserves_exact_precision()
    {
        var points = Enumerable.Range(1, 100)
            .Select(i => new PointInfo(
                $"P{i:D3}",
                new Quantity(i * 1.123456789012345, EngineeringUnit.Meter),
                new Quantity(-i * 0.987654321098765, EngineeringUnit.Meter),
                new Quantity(3.5 + i * 0.000123456789, EngineeringUnit.Meter)))
            .ToArray();

        var full = CompactInspectionTableFactory.FormatPoints(points, points.Length, ResultDetail.Full);
        var compact = CompactInspectionTableFactory.FormatPoints(points, points.Length, ResultDetail.Compact);

        var fullBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(full, JsonOptions));
        var compactBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(compact, JsonOptions));

        Assert.True(compactBytes < fullBytes * 0.50, $"Expected >50% reduction for 100 points: full={fullBytes}B, compact={compactBytes}B");
        Assert.Equal(100, compact.TotalCount);
        Assert.Equal(100, compact.ReturnedCount);
        Assert.False(compact.Truncated);
        Assert.NotNull(compact.Table);
        Assert.Equal(["name", "x", "y", "z"], compact.Table!.Columns);
        Assert.Equal("m", compact.Table.Units!["x"]);
        Assert.Equal("m", compact.Table.Units["y"]);
        Assert.Equal("m", compact.Table.Units["z"]);

        for (var i = 0; i < points.Length; i++)
        {
            Assert.Equal(points[i].Name, compact.Table.Rows[i][0]);
            Assert.Equal(points[i].X.Value, compact.Table.Rows[i][1]);
            Assert.Equal(points[i].Y.Value, compact.Table.Rows[i][2]);
            Assert.Equal(points[i].Z.Value, compact.Table.Rows[i][3]);
        }
    }

    [Fact]
    public void Compact_frames_and_areas_100_items_reduce_bytes_and_preserve_all_fields()
    {
        var frames = Enumerable.Range(1, 100)
            .Select(i => new FrameInfo($"F{i:D3}", $"P{i:D3}", $"P{i + 1:D3}", i % 2 == 0 ? "W14X90" : "W18X50", i % 5 == 0 ? "AUTO_COL" : null))
            .ToArray();
        var areas = Enumerable.Range(1, 100)
            .Select(i => new AreaInfo($"A{i:D3}", [$"P{i}", $"P{i + 1}", $"P{i + 2}", $"P{i + 3}"], "SLAB200", $"S{i}", $"Story{(i % 5) + 1}"))
            .ToArray();

        var fullFramesBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(CompactInspectionTableFactory.FormatFrames(frames, 100, ResultDetail.Full), JsonOptions));
        var compactFrames = CompactInspectionTableFactory.FormatFrames(frames, 100, ResultDetail.Compact);
        var compactFramesBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(compactFrames, JsonOptions));

        var fullAreasBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(CompactInspectionTableFactory.FormatAreas(areas, 100, ResultDetail.Full), JsonOptions));
        var compactAreas = CompactInspectionTableFactory.FormatAreas(areas, 100, ResultDetail.Compact);
        var compactAreasBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(compactAreas, JsonOptions));

        Assert.True(compactFramesBytes < fullFramesBytes * 0.55, $"Expected >45% reduction for 100 frames: full={fullFramesBytes}B, compact={compactFramesBytes}B");
        Assert.True(compactAreasBytes < fullAreasBytes * 0.65, $"Expected >35% reduction for 100 areas: full={fullAreasBytes}B, compact={compactAreasBytes}B");
        Assert.Equal("W14X90", compactFrames.Table!.Rows[1][3]);
        Assert.Equal("AUTO_COL", compactFrames.Table.Rows[4][4]);
        Assert.Equal(areas[0].PointNames, compactAreas.Table!.Rows[0][1]);
    }

    [Fact]
    public void Compact_load_assignments_100_items_hoists_component_units_and_preserves_exact_precision()
    {
        var loads = Enumerable.Range(1, 100)
            .Select(i => new LoadAssignmentInfo(
                "point",
                $"P{i:D3}",
                "DEAD",
                "Force",
                "Global",
                6,
                new Dictionary<string, CanonicalValue>
                {
                    ["f1"] = new(0.123456789012345 * i, "kN"),
                    ["f2"] = new(-0.234567890123456 * i, "kN"),
                    ["f3"] = new(-25.55555555555555 - i * 0.01, "kN"),
                    ["m1"] = new(0.0, "kN-m"),
                    ["m2"] = new(1.543210987654321, "kN-m"),
                    ["m3"] = new(-0.0000123456789, "kN-m")
                }))
            .ToArray();

        var full = CompactInspectionTableFactory.FormatLoadAssignments(loads, 100, ResultDetail.Full);
        var compact = CompactInspectionTableFactory.FormatLoadAssignments(loads, 100, ResultDetail.Compact);

        var fullBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(full, JsonOptions));
        var compactBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(compact, JsonOptions));

        Assert.True(compactBytes < fullBytes * 0.45, $"Expected >55% reduction for 100 load assignments: full={fullBytes}B, compact={compactBytes}B");
        Assert.NotNull(compact.Table);
        Assert.Equal("kN", compact.Table!.Units!["f3"]);
        Assert.Equal("kN-m", compact.Table.Units["m2"]);

        var f3Idx = compact.Table.Columns.ToList().IndexOf("f3");
        var m2Idx = compact.Table.Columns.ToList().IndexOf("m2");
        for (var i = 0; i < loads.Length; i++)
        {
            Assert.Equal(loads[i].Components["f3"].Value, compact.Table.Rows[i][f3Idx]);
            Assert.Equal(loads[i].Components["m2"].Value, compact.Table.Rows[i][m2Idx]);
        }
    }

    [Fact]
    public void Compact_load_assignments_with_heterogeneous_units_preserves_per_cell_canonical_values()
    {
        var loads = new[]
        {
            new LoadAssignmentInfo("frame", "F1", "DEAD", "Distributed", "Global", 10, new Dictionary<string, CanonicalValue> { ["value"] = new(-12.5, "kN/m") }),
            new LoadAssignmentInfo("area", "A1", "DEAD", "Uniform", "Global", 6, new Dictionary<string, CanonicalValue> { ["value"] = new(-4.75, "kN/m^2") })
        };

        var compact = CompactInspectionTableFactory.FormatLoadAssignments(loads, 2, ResultDetail.Compact, fields: ["object_name", "value"]);
        Assert.Null(compact.Table!.Units);
        Assert.Equal(new CanonicalValue(-12.5, "kN/m"), compact.Table.Rows[0][1]);
        Assert.Equal(new CanonicalValue(-4.75, "kN/m^2"), compact.Table.Rows[1][1]);
    }

    [Fact]
    public void Compact_stories_and_object_details_hoist_units_and_support_summary_count_only_and_projection()
    {
        var stories = new[]
        {
            new StoryInfo("Story1", new Quantity(3.25, EngineeringUnit.Meter), new Quantity(3.25, EngineeringUnit.Meter), true, null),
            new StoryInfo("Story2", new Quantity(6.75, EngineeringUnit.Meter), new Quantity(3.5, EngineeringUnit.Meter), false, "Story1")
        };
        var details = new[]
        {
            new ObjectDetailsInfo(
                "frame", "F1", "B1", "Story1", [0d, 0d, 0d], false, "D1", null, null, [1d, 1d, 1d, 1d, 0.35d, 0.35d, 1d, 1d],
                new FrameReleaseInfo([false, false, false, false, true, true], [false, false, false, false, false, false], [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0]),
                new FrameEndOffsetInfo(false, new Quantity(0.25, EngineeringUnit.Meter), new Quantity(0.30, EngineeringUnit.Meter), 0.5))
        };

        var storyCompact = CompactInspectionTableFactory.FormatStories(stories, totalCount: 10, ResultDetail.Compact, fields: ["name", "elevation"], nextCursor: "cursor-2");
        Assert.Equal(10, storyCompact.TotalCount);
        Assert.Equal(2, storyCompact.ReturnedCount);
        Assert.True(storyCompact.Truncated);
        Assert.Equal("cursor-2", storyCompact.NextCursor);
        Assert.Equal(["name", "elevation"], storyCompact.Table!.Columns);
        Assert.Equal("m", storyCompact.Table.Units!["elevation"]);
        Assert.Equal(6.75, storyCompact.Table.Rows[1][1]);

        var storyCountOnly = CompactInspectionTableFactory.FormatStories(stories, totalCount: 10, countOnly: true);
        Assert.Equal(10, storyCountOnly.TotalCount);
        Assert.Equal(0, storyCountOnly.ReturnedCount);
        Assert.True(storyCountOnly.Truncated);
        Assert.Null(storyCountOnly.Table);
        Assert.Null(storyCountOnly.Items);
        Assert.Null(storyCountOnly.Summary);

        var storySummary = CompactInspectionTableFactory.FormatStories(stories, totalCount: 2, ResultDetail.Summary);
        Assert.Equal(0, storySummary.ReturnedCount);
        Assert.True(storySummary.Truncated);
        Assert.NotNull(storySummary.Summary);

        var detailCompact = CompactInspectionTableFactory.FormatObjectDetails(details, 1, ResultDetail.Compact);
        Assert.Equal("m", detailCompact.Table!.Units!["end_offset_start"]);
        Assert.Equal("m", detailCompact.Table.Units["end_offset_end"]);
        var startIdx = detailCompact.Table.Columns.ToList().IndexOf("end_offset_start");
        Assert.Equal(0.25, detailCompact.Table.Rows[0][startIdx]);

        var badField = Assert.Throws<EtabsMcpException>(() =>
            CompactInspectionTableFactory.FormatStories(stories, 2, ResultDetail.Compact, fields: ["nonexistent"]));
        Assert.Equal(ErrorCode.InvalidFilter, badField.Code);
    }

    [Fact]
    public void Compact_points_rejects_inconsistent_units_in_fixed_quantity_column()
    {
        var mixed = new[]
        {
            new PointInfo("P1", new Quantity(1.0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter)),
            new PointInfo("P2", new Quantity(1000.0, EngineeringUnit.Millimeter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter))
        };

        var error = Assert.Throws<EtabsMcpException>(() => CompactInspectionTableFactory.FormatPoints(mixed, 2, ResultDetail.Compact));
        Assert.Equal(ErrorCode.InvalidUnits, error.Code);
    }

    [Fact]
    public async Task Change_set_preview_does_not_echo_raw_operations_and_bounds_large_batches_while_apply_executes_all()
    {
        var root = Path.Combine(Path.GetTempPath(), $"etabs-w2-cs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var modelPath = Path.Combine(root, "model.edb");
            File.WriteAllText(modelPath, "fixture");

            var gateway = new MiniChangeGateway();
            gateway.ExistingSections.Add("W18X50");
            var operations = new List<ChangeSetOperation>(100);
            for (var i = 1; i <= 100; i++)
            {
                var frame = $"F{i:D3}";
                gateway.Sections[frame] = "W14X30";
                operations.Add(new ChangeSetOperation("modify_frame_section_assignment", $"op{i:D3}", frame, Section: "W18X50"));
            }

            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.Attached);
            session.OpenModel(modelPath);
            var approvalGate = new InMemoryHumanApprovalGate();
            var service = new ChangeSetService(gateway, new NoopLifecycle(), session, new PathAllowlist([root]), new ConfirmationTokenStore(approvalGate: approvalGate));

            var preview = await service.PreviewAsync("cs-large", "r0", operations);

            var previewJson = JsonSerializer.Serialize(preview, JsonOptions);
            var rawOpsJson = JsonSerializer.Serialize(operations, JsonOptions);
            using var doc = JsonDocument.Parse(previewJson);
            var rootElem = doc.RootElement;

            Assert.False(rootElem.TryGetProperty("operations", out _));
            Assert.Equal("cs-large", rootElem.GetProperty("change_set_id").GetString());
            Assert.Equal("r0", rootElem.GetProperty("model_revision").GetString());
            Assert.Equal(100, rootElem.GetProperty("operation_count").GetInt32());
            Assert.Equal(100, rootElem.GetProperty("affected_objects").GetProperty("total_count").GetInt32());
            Assert.Equal(50, rootElem.GetProperty("affected_objects").GetProperty("returned_count").GetInt32());
            Assert.True(rootElem.GetProperty("affected_objects").GetProperty("truncated").GetBoolean());
            Assert.Equal(50, rootElem.GetProperty("material_changes").GetArrayLength());
            Assert.True(rootElem.GetProperty("material_changes_truncated").GetBoolean());
            Assert.Contains("assign frame 'F001' section 'W14X30' -> 'W18X50'", rootElem.GetProperty("material_changes")[0].GetString());
            Assert.Equal("valid", rootElem.GetProperty("validation_status").GetString());
            Assert.False(string.IsNullOrWhiteSpace(rootElem.GetProperty("payload_digest").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(rootElem.GetProperty("approval_required_note").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(rootElem.GetProperty("confirmation_token").GetString()));
            Assert.True(Encoding.UTF8.GetByteCount(previewJson) < Encoding.UTF8.GetByteCount(rawOpsJson),
                $"Expected compact preview ({Encoding.UTF8.GetByteCount(previewJson)}B) to be smaller than raw ops ({Encoding.UTF8.GetByteCount(rawOpsJson)}B)");

            approvalGate.Approve(preview.ConfirmationToken);
            var applied = await service.ApplyAsync("cs-large", preview.ConfirmationToken);
            Assert.Equal(100, applied.AppliedOperationIds.Count);
            Assert.All(gateway.Sections.Values, section => Assert.Equal("W18X50", section));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void Configuration_defaults_and_validates_max_model_visible_response_bytes_and_env_override()
    {
        var originalEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesEnvVar);
        var originalConfigEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesConfigEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesEnvVar, null);
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesConfigEnvVar, null);

            var defaults = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                @"C:\EtabsMcpData\audit.jsonl");
            Assert.Equal(1_000_000, defaults.MaxStructuredResponseBytes);
            Assert.Equal(65_536, defaults.MaxModelVisibleResponseBytes);

            var clamped = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                @"C:\EtabsMcpData\audit.jsonl",
                maxStructuredResponseBytes: 4_096);
            Assert.Equal(4_096, clamped.MaxModelVisibleResponseBytes);

            var custom = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                @"C:\EtabsMcpData\audit.jsonl",
                maxStructuredResponseBytes: 500_000,
                maxModelVisibleResponseBytes: 32_768);
            Assert.Equal(32_768, custom.MaxModelVisibleResponseBytes);

            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesEnvVar, "24576");
            var fromEnv = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                @"C:\EtabsMcpData\audit.jsonl");
            Assert.Equal(24_576, fromEnv.MaxModelVisibleResponseBytes);

            Assert.Throws<ArgumentOutOfRangeException>(() => EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                @"C:\EtabsMcpData\audit.jsonl",
                maxModelVisibleResponseBytes: 512));

            Assert.Throws<ArgumentOutOfRangeException>(() => EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                @"C:\EtabsMcpData\audit.jsonl",
                maxStructuredResponseBytes: 10_000,
                maxModelVisibleResponseBytes: 20_000));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesEnvVar, originalEnv);
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesConfigEnvVar, originalConfigEnv);
        }
    }

    private sealed class MiniChangeGateway : IEtabsChangeGateway
    {
        public Dictionary<string, string> Sections { get; } = [];
        public HashSet<string> ExistingSections { get; } = [];
        public Task<bool> IsModelLockedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string?> GetFrameSectionAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult(Sections.TryGetValue(frameName, out var s) ? s : null);
        public Task<bool> FrameSectionExistsAsync(string sectionName, CancellationToken cancellationToken = default) => Task.FromResult(ExistingSections.Contains(sectionName));
        public Task SetFrameSectionAsync(string frameName, string sectionName, CancellationToken cancellationToken = default) { Sections[frameName] = sectionName; return Task.CompletedTask; }
        public Task<bool[]?> GetPointRestraintAsync(string pointName, CancellationToken cancellationToken = default) => Task.FromResult<bool[]?>(null);
        public Task SetPointRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<FrameReleaseState?> GetFrameReleasesAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<FrameReleaseState?>(null);
        public Task SetFrameReleasesAsync(string frameName, IReadOnlyList<bool> start, IReadOnlyList<bool> end, IReadOnlyList<double> partialStart, IReadOnlyList<double> partialEnd, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<FrameEndOffsetState?> GetFrameEndOffsetAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<FrameEndOffsetState?>(null);
        public Task SetFrameEndOffsetAsync(string frameName, FrameEndOffsetState value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<StaticLoadCaseState?> GetStaticLoadCaseAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult<StaticLoadCaseState?>(null);
        public Task<bool> LoadPatternExistsAsync(string patternName, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetStaticLoadCaseAsync(string caseName, StaticLoadCaseState value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<ResponseComboState?> GetResponseComboAsync(string comboName, CancellationToken cancellationToken = default) => Task.FromResult<ResponseComboState?>(null);
        public Task<bool> LinearStaticLoadCaseExistsAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetResponseComboAsync(string comboName, ResponseComboState value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteFrameAsync(string frameName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RenameFrameAsync(string frameName, string newName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveCurrentAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsChangeAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoopLifecycle : IEtabsGateway
    {
        public Task<EtabsMcp.Domain.Gateway.EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EtabsMcp.Domain.Gateway.EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
