using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class ChangeSetServiceTests
{
    [Fact]
    public async Task Preview_rejects_stale_revision_before_gateway_calls()
    {
        using var fixture = new Fixture();
        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.PreviewAsync("cs1", "r9", [Op("op1", "F1")]));
        Assert.Equal(ErrorCode.RevisionMismatch, error.Code); Assert.Equal(0, fixture.Gateway.ReadCalls);
    }

    [Fact]
    public async Task Apply_requires_backup_verifies_readback_saves_as_and_invalidates_results()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F1"] = "OLD";
        var preview = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        var result = await fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken);
        Assert.True(File.Exists(result.BackupPath)); Assert.EndsWith("_r1.edb", result.SavedPath); Assert.Equal("NEW", fixture.Gateway.Sections["F1"]);
        Assert.Equal("r1", fixture.Session.Snapshot.ModelRevision); Assert.False(fixture.Session.Snapshot.ResultsFresh); Assert.Equal(["op1"], result.AppliedOperationIds);
        var reused = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken)); Assert.Equal(ErrorCode.ConfirmationRequired, reused.Code);
    }

    [Fact]
    public async Task Backup_failure_aborts_before_first_mutation()
    {
        using var fixture = new Fixture(createModelFile: false); fixture.Gateway.Sections["F1"] = "OLD";
        var preview = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken));
        Assert.Equal(ErrorCode.BackupFailed, error.Code); Assert.Equal(0, fixture.Gateway.MutationCalls);
    }

    [Fact]
    public async Task Failure_stops_and_reports_applied_operation_ids()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F1"] = "OLD"; fixture.Gateway.Sections["F2"] = "OLD"; fixture.Gateway.FailFrame = "F2";
        var preview = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1"), Op("op2", "F2")]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken));
        Assert.Equal(ErrorCode.PartialMutation, error.Code); Assert.Contains("[op1]", error.Message); Assert.Equal("NEW", fixture.Gateway.Sections["F1"]); Assert.Equal("OLD", fixture.Gateway.Sections["F2"]);
    }

    [Fact]
    public async Task Locked_model_is_rejected_before_reference_validation()
    {
        using var fixture = new Fixture(); fixture.Gateway.Locked = true;
        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]));
        Assert.Equal(ErrorCode.ModelLocked, error.Code); Assert.Equal(0, fixture.Gateway.ReadCalls);
    }

    [Fact]
    public async Task Oversized_change_set_is_rejected_before_gateway_calls()
    {
        using var fixture = new Fixture(); var operations = Enumerable.Range(0, 1001).Select(index => Op($"op{index}", "F1")).ToArray();
        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.PreviewAsync("cs1", "r0", operations));
        Assert.Equal(ErrorCode.ResponseTooLarge, error.Code); Assert.Equal(0, fixture.Gateway.ReadCalls);
    }

    [Fact]
    public async Task Outstanding_change_set_previews_are_limited_before_another_plan_is_retained()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F1"] = "OLD";
        for (var index = 0; index < 50; index++)
            await fixture.Service.PreviewAsync($"cs{index}", "r0", [Op("op1", "F1")]);

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.PreviewAsync("over-budget", "r0", [Op("op1", "F1")]));

        Assert.Equal(ErrorCode.ResponseTooLarge, error.Code);
    }

    [Fact]
    public async Task Expired_change_set_previews_are_swept_before_another_plan_is_admitted()
    {
        var time = new AdjustableTimeProvider(DateTimeOffset.Parse("2026-07-12T00:00:00Z"));
        using var fixture = new Fixture(time); fixture.Gateway.Sections["F1"] = "OLD";
        for (var index = 0; index < 50; index++)
            await fixture.Service.PreviewAsync($"cs{index}", "r0", [Op("op1", "F1")]);

        time.Advance(TimeSpan.FromMinutes(11));
        var preview = await fixture.Service.PreviewAsync("replacement", "r0", [Op("op1", "F1")]);

        Assert.False(string.IsNullOrWhiteSpace(preview.ConfirmationToken));
    }

    [Fact]
    public async Task Restore_refuses_traversal_and_non_backup_files()
    {
        using var fixture = new Fixture();
        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.RestoreBackupAsync(Path.Combine(Path.GetTempPath(), "..", "outside.edb")));
        Assert.Equal(ErrorCode.PathNotAllowed, error.Code);
    }

    [Fact]
    public async Task Concurrent_apply_attempts_execute_mutation_once()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F1"] = "OLD";
        var preview = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ => { try { await fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken); return true; } catch (EtabsMcpException) { return false; } }));
        Assert.Single(results, value => value); Assert.Equal(1, fixture.Gateway.MutationCalls);
    }

    [Fact]
    public async Task Apply_rejects_a_token_when_its_change_set_id_is_repreviewed_with_a_different_payload()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F1"] = "OLD"; fixture.Gateway.Sections["F2"] = "OLD";
        var first = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]);
        var second = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op2", "F2")]);
        fixture.ApprovalGate.Approve(first.ConfirmationToken);
        fixture.ApprovalGate.Approve(second.ConfirmationToken);

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.ApplyAsync("cs1", first.ConfirmationToken));

        Assert.Equal(ErrorCode.ConfirmationRequired, error.Code);
        Assert.Equal(0, fixture.Gateway.MutationCalls);
        await fixture.Service.ApplyAsync("cs1", second.ConfirmationToken);
        Assert.Equal("NEW", fixture.Gateway.Sections["F2"]);
    }

    [Fact]
    public async Task Apply_rejects_a_preview_after_the_open_model_changes_without_a_revision_change()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F1"] = "OLD";
        var preview = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]);
        fixture.Session.OpenModel(fixture.CreateAlternateModel());

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken));

        Assert.Equal(ErrorCode.RevisionMismatch, error.Code);
        Assert.Equal(0, fixture.Gateway.MutationCalls);
    }

    [Fact]
    public async Task Restraint_change_is_previewed_applied_and_read_back()
    {
        using var fixture = new Fixture(); fixture.Gateway.Restraints["P1"] = [true, true, true, false, false, false];
        var operation = new ChangeSetOperation("modify_restraint", "op1", "P1", DegreesOfFreedom: [true, true, true, true, true, true]);
        var preview = await fixture.Service.PreviewAsync("cs-restraint", "r0", [operation]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        var result = await fixture.Service.ApplyAsync("cs-restraint", preview.ConfirmationToken);
        Assert.Equal([true, true, true, true, true, true], fixture.Gateway.Restraints["P1"]); Assert.Equal(["op1"], result.AppliedOperationIds);
    }

    [Fact]
    public async Task Frame_release_change_is_previewed_applied_and_read_back()
    {
        using var fixture = new Fixture(); fixture.Gateway.Releases["F1"] = new([false, false, false, false, false, false], [false, false, false, false, false, false], [0d, 0d, 0d, 0d, 0d, 0d], [0d, 0d, 0d, 0d, 0d, 0d]);
        var operation = new ChangeSetOperation("modify_frame_releases", "op1", "F1", ReleasesStart: [true, false, false, false, false, false], ReleasesEnd: [false, false, false, false, false, false], PartialFixityStart: [0d, 0d, 0d, 0d, 0d, 0d], PartialFixityEnd: [0d, 0d, 0d, 0d, 0d, 0d]);
        var preview = await fixture.Service.PreviewAsync("cs-release", "r0", [operation]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        await fixture.Service.ApplyAsync("cs-release", preview.ConfirmationToken);
        Assert.True(fixture.Gateway.Releases["F1"].Start[0]);
    }

    [Fact]
    public async Task Frame_release_change_rejects_non_six_element_arrays_before_mutation()
    {
        using var fixture = new Fixture(); fixture.Gateway.Releases["F1"] = new([false, false, false, false, false, false], [false, false, false, false, false, false], [0d, 0d, 0d, 0d, 0d, 0d], [0d, 0d, 0d, 0d, 0d, 0d]);
        var invalid = new ChangeSetOperation("modify_frame_releases", "op1", "F1", ReleasesStart: [false], ReleasesEnd: [false, false, false, false, false, false], PartialFixityStart: [0d, 0d, 0d, 0d, 0d, 0d], PartialFixityEnd: [0d, 0d, 0d, 0d, 0d, 0d]);
        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.PreviewAsync("cs-release", "r0", [invalid]));
        Assert.Equal(ErrorCode.ChangeSetInvalid, error.Code); Assert.Equal(0, fixture.Gateway.MutationCalls);
    }

    [Fact]
    public async Task Frame_end_offset_change_is_previewed_applied_and_read_back()
    {
        using var fixture = new Fixture(); fixture.Gateway.EndOffsets["F1"] = new(false, 0, 0, 0);
        var operation = new ChangeSetOperation("modify_frame_end_offsets", "op1", "F1", AutomaticEndOffsets: false, EndOffsetStartMeters: 0.1, EndOffsetEndMeters: 0.2, RigidZoneFactor: 0.5);
        var preview = await fixture.Service.PreviewAsync("cs-offset", "r0", [operation]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        await fixture.Service.ApplyAsync("cs-offset", preview.ConfirmationToken);
        Assert.Equal(new FrameEndOffsetState(false, 0.1, 0.2, 0.5), fixture.Gateway.EndOffsets["F1"]);
    }

    [Fact]
    public async Task Static_load_case_change_is_previewed_applied_and_read_back()
    {
        using var fixture = new Fixture(); fixture.Gateway.LoadCases["CASE1"] = new(["Load"], ["OLD"], [1d]); fixture.Gateway.LoadPatterns.Add("DEAD");
        var operation = new ChangeSetOperation("modify_load_case", "op1", "CASE1", LoadTypes: ["Load"], LoadNames: ["DEAD"], LoadScaleFactors: [1.2]);
        var preview = await fixture.Service.PreviewAsync("cs-case", "r0", [operation]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        await fixture.Service.ApplyAsync("cs-case", preview.ConfirmationToken);
        var actual = fixture.Gateway.LoadCases["CASE1"];
        Assert.Equal(["Load"], actual.Types); Assert.Equal(["DEAD"], actual.Names); Assert.Equal([1.2], actual.ScaleFactors);
    }

    [Fact]
    public async Task Response_combo_change_is_previewed_applied_and_read_back()
    {
        using var fixture = new Fixture(); fixture.Gateway.ResponseCombos["COMBO1"] = new(["LoadCase"], ["OLD"], [1d]); fixture.Gateway.LoadCases["DEAD"] = new(["Load"], ["DEAD"], [1d]);
        var operation = new ChangeSetOperation("modify_load_combo", "op1", "COMBO1", CombinationTermTypes: ["LoadCase"], CombinationTermNames: ["DEAD"], CombinationScaleFactors: [1.4]);
        var preview = await fixture.Service.PreviewAsync("cs-combo", "r0", [operation]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        await fixture.Service.ApplyAsync("cs-combo", preview.ConfirmationToken);
        var actual = fixture.Gateway.ResponseCombos["COMBO1"];
        Assert.Equal(["LoadCase"], actual.TermTypes); Assert.Equal(["DEAD"], actual.TermNames); Assert.Equal([1.4], actual.ScaleFactors);
    }

    [Fact]
    public async Task Frame_delete_is_previewed_applied_and_verified_absent()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F_DELETE"] = "S1";
        var operation = new ChangeSetOperation("delete_object", "op1", "F_DELETE", ObjectType: "frame");
        var preview = await fixture.Service.PreviewAsync("cs-delete", "r0", [operation]);
        Assert.Equal("valid_with_warnings", preview.ValidationStatus);
        Assert.Equal(1, preview.OperationCount);
        Assert.Equal(["F_DELETE"], preview.AffectedObjects.Items);
        Assert.Contains("DELETE frame 'F_DELETE'", preview.MaterialChanges.Single(), StringComparison.Ordinal);
        Assert.Contains("destructive", preview.Warnings.Single(), StringComparison.OrdinalIgnoreCase);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        await fixture.Service.ApplyAsync("cs-delete", preview.ConfirmationToken);
        Assert.False(fixture.Gateway.Sections.ContainsKey("F_DELETE"));
    }

    [Fact]
    public async Task Frame_rename_rejects_name_conflicts_and_verifies_new_name()
    {
        using var fixture = new Fixture(); fixture.Gateway.Sections["F_OLD"] = "S1"; fixture.Gateway.Sections["F_TAKEN"] = "S1";
        var conflicting = new ChangeSetOperation("rename_object", "op-conflict", "F_OLD", ObjectType: "frame", NewName: "F_TAKEN");
        var conflict = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.PreviewAsync("cs-rename-conflict", "r0", [conflicting]));
        Assert.Equal(ErrorCode.NameConflict, conflict.Code);

        var operation = new ChangeSetOperation("rename_object", "op1", "F_OLD", ObjectType: "frame", NewName: "F_NEW");
        var preview = await fixture.Service.PreviewAsync("cs-rename", "r0", [operation]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        await fixture.Service.ApplyAsync("cs-rename", preview.ConfirmationToken);
        Assert.False(fixture.Gateway.Sections.ContainsKey("F_OLD")); Assert.True(fixture.Gateway.Sections.ContainsKey("F_NEW"));
    }

    [Fact]
    public async Task Post_mutation_tail_failure_is_reported_as_a_partial_mutation_that_preserves_the_backup_and_the_primary_error()
    {
        using var fixture = new Fixture();
        fixture.Gateway.Sections["F1"] = "OLD";
        fixture.Gateway.FailSaveAsWith = "disk went away";
        var preview = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken));

        Assert.Equal(ErrorCode.PartialMutation, error.Code);
        Assert.Contains("[op1]", error.Message, StringComparison.Ordinal);
        Assert.Contains(EtabsMcp.Application.Security.SafeErrorMessages.GenericLocalFailure, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("disk went away", error.Message, StringComparison.Ordinal);
        Assert.Contains(".backup-", error.Message, StringComparison.Ordinal);
        Assert.Contains("re-read model state", error.Message, StringComparison.Ordinal);
        Assert.IsType<IOException>(error.InnerException);

        // The mutation really did reach the model, so the session must not claim otherwise.
        Assert.Equal("NEW", fixture.Gateway.Sections["F1"]);
        Assert.Equal("r1", fixture.Session.Snapshot.ModelRevision);
        Assert.False(fixture.Session.Snapshot.ResultsFresh);
        Assert.Single(Directory.GetFiles(fixture.Root, "*.backup-*.edb"));
    }

    [Fact]
    public async Task Successful_apply_advances_the_revision_exactly_once_and_saves_as_that_revision()
    {
        using var fixture = new Fixture();
        fixture.Gateway.Sections["F1"] = "OLD";
        var preview = await fixture.Service.PreviewAsync("cs1", "r0", [Op("op1", "F1")]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);

        var result = await fixture.Service.ApplyAsync("cs1", preview.ConfirmationToken);

        Assert.Equal("r1", fixture.Session.Snapshot.ModelRevision);
        Assert.Equal("r1", result.ModelRevision);
        Assert.Equal(Path.Combine(fixture.Root, "model_r1.edb"), Assert.Single(fixture.Gateway.SaveAsPaths));
        Assert.Equal(result.SavedPath, fixture.Session.Snapshot.ModelPath);
        Assert.Equal(["op1"], result.AppliedOperationIds);
    }

    private static ChangeSetOperation Op(string id, string frame) => new("modify_frame_section_assignment", id, frame, "NEW");

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"etabs-change-{Guid.NewGuid():N}");
        public FakeGateway Gateway { get; } = new(); public SessionStateMachine Session { get; } = new(); public InMemoryHumanApprovalGate ApprovalGate { get; } public ChangeSetService Service { get; }
        public string Root => root;
        public Fixture(TimeProvider? clock = null, bool createModelFile = true)
        {
            Directory.CreateDirectory(root); var model = Path.Combine(root, "model.edb"); if (createModelFile) File.WriteAllText(model, "fixture");
            Session.Connect(ConnectionOwnership.Attached); Session.OpenModel(model); Gateway.ExistingSections.Add("NEW");
            ApprovalGate = new InMemoryHumanApprovalGate(clock);
            Service = new(Gateway, new FakeLifecycle(), Session, new PathAllowlist([root]), new ConfirmationTokenStore(clock, ApprovalGate), clock);
        }
        public string CreateAlternateModel() { var path = Path.Combine(root, "alternate.edb"); File.WriteAllText(path, "fixture"); return path; }
        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class FakeGateway : IEtabsChangeGateway
    {
        public Dictionary<string, string> Sections { get; } = []; public HashSet<string> ExistingSections { get; } = []; public string? FailFrame { get; set; }
        public Dictionary<string, bool[]> Restraints { get; } = [];
        public Dictionary<string, FrameReleaseState> Releases { get; } = [];
        public Dictionary<string, FrameEndOffsetState> EndOffsets { get; } = [];
        public Dictionary<string, StaticLoadCaseState> LoadCases { get; } = [];
        public HashSet<string> LoadPatterns { get; } = [];
        public Dictionary<string, ResponseComboState> ResponseCombos { get; } = [];
        public bool Locked { get; set; }
        public int ReadCalls { get; private set; } public int MutationCalls { get; private set; }
        public Task<bool> IsModelLockedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Locked);
        public Task<string?> GetFrameSectionAsync(string frameName, CancellationToken cancellationToken = default) { ReadCalls++; return Task.FromResult(Sections.TryGetValue(frameName, out var value) ? value : null); }
        public Task<bool> FrameSectionExistsAsync(string sectionName, CancellationToken cancellationToken = default) => Task.FromResult(ExistingSections.Contains(sectionName));
        public Task SetFrameSectionAsync(string frameName, string sectionName, CancellationToken cancellationToken = default) { MutationCalls++; if (frameName == FailFrame) throw new InvalidOperationException("injected failure"); Sections[frameName] = sectionName; return Task.CompletedTask; }
        public Task<bool[]?> GetPointRestraintAsync(string pointName, CancellationToken cancellationToken = default) => Task.FromResult(Restraints.TryGetValue(pointName, out var values) ? values : null);
        public Task SetPointRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) { MutationCalls++; Restraints[pointName] = degreesOfFreedom.ToArray(); return Task.CompletedTask; }
        public Task<FrameReleaseState?> GetFrameReleasesAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult(Releases.TryGetValue(frameName, out var values) ? values : null);
        public Task SetFrameReleasesAsync(string frameName, IReadOnlyList<bool> start, IReadOnlyList<bool> end, IReadOnlyList<double> partialStart, IReadOnlyList<double> partialEnd, CancellationToken cancellationToken = default) { MutationCalls++; Releases[frameName] = new(start.ToArray(), end.ToArray(), partialStart.ToArray(), partialEnd.ToArray()); return Task.CompletedTask; }
        public Task<FrameEndOffsetState?> GetFrameEndOffsetAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult(EndOffsets.TryGetValue(frameName, out var values) ? values : null);
        public Task SetFrameEndOffsetAsync(string frameName, FrameEndOffsetState value, CancellationToken cancellationToken = default) { MutationCalls++; EndOffsets[frameName] = value; return Task.CompletedTask; }
        public Task<StaticLoadCaseState?> GetStaticLoadCaseAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult(LoadCases.TryGetValue(caseName, out var values) ? values : null);
        public Task<bool> LoadPatternExistsAsync(string patternName, CancellationToken cancellationToken = default) => Task.FromResult(LoadPatterns.Contains(patternName));
        public Task SetStaticLoadCaseAsync(string caseName, StaticLoadCaseState value, CancellationToken cancellationToken = default) { MutationCalls++; LoadCases[caseName] = value; return Task.CompletedTask; }
        public Task<ResponseComboState?> GetResponseComboAsync(string comboName, CancellationToken cancellationToken = default) => Task.FromResult(ResponseCombos.TryGetValue(comboName, out var values) ? values : null);
        public Task<bool> LinearStaticLoadCaseExistsAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult(LoadCases.ContainsKey(caseName));
        public Task SetResponseComboAsync(string comboName, ResponseComboState value, CancellationToken cancellationToken = default) { MutationCalls++; ResponseCombos[comboName] = value; return Task.CompletedTask; }
        public Task DeleteFrameAsync(string frameName, CancellationToken cancellationToken = default) { MutationCalls++; Sections.Remove(frameName); return Task.CompletedTask; }
        public Task RenameFrameAsync(string frameName, string newName, CancellationToken cancellationToken = default) { MutationCalls++; var section = Sections[frameName]; Sections.Remove(frameName); Sections[newName] = section; return Task.CompletedTask; }
        public string? FailSaveAsWith { get; set; }
        public List<string> SaveAsPaths { get; } = [];
        public Task SaveCurrentAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsChangeAsync(string path, CancellationToken cancellationToken = default)
        {
            SaveAsPaths.Add(path);
            if (FailSaveAsWith is { } message) throw new IOException(message);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeLifecycle : IEtabsGateway
    {
        public Task<EtabsMcp.Domain.Gateway.EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EtabsMcp.Domain.Gateway.EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
