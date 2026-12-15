using System.Diagnostics;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.IntegrationTests;

[Collection("ETABS Live")]
public sealed class EtabsGatewayIntegrationTests
{
    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Attach_heartbeat_and_disconnect_leave_the_running_application_open()
    {
        var processCountBefore = Process.GetProcessesByName("ETABS").Length;
        await using var gateway = new EtabsGateway();

        var connection = await gateway.AttachAsync();
        var alive = await gateway.HeartbeatAsync();
        var snapshot = string.IsNullOrWhiteSpace(connection.ModelPath) ? null : await gateway.ReadSnapshotAsync();
        await gateway.DisconnectAsync();

        Assert.StartsWith("22.", connection.Version, StringComparison.Ordinal);
        Assert.True(alive);
        if (snapshot is not null)
        {
            Assert.Equal(connection.ModelPath, snapshot.File.Path);
            Assert.Equal(snapshot.Stories.Count, snapshot.Counts.Stories);
            Assert.All(snapshot.Stories, story =>
            {
                Assert.Equal(EngineeringUnit.Meter, story.Elevation.Unit);
                Assert.Equal(EngineeringUnit.Meter, story.Height.Unit);
            });
            Assert.True(snapshot.Counts.Points >= 0);
            Assert.True(snapshot.Counts.Frames >= 0);
            Assert.True(snapshot.Counts.Areas >= 0);
        }
        Assert.Equal(processCountBefore, Process.GetProcessesByName("ETABS").Length);
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Result_reads_restore_the_caller_s_prior_output_case_selection()
    {
        await using var gateway = new EtabsGateway();
        var connection = await gateway.AttachAsync();
        if (string.IsNullOrWhiteSpace(connection.ModelPath))
        {
            // No model is open in the attached instance; the selection-restore
            // behavior under test has nothing to operate on. Mirrors the
            // no-model skip already used by Attach_heartbeat_and_disconnect above.
            await gateway.DisconnectAsync();
            return;
        }

        var snapshot = await gateway.ReadSnapshotAsync();
        var caseNames = (snapshot.LoadCases ?? [])
            .Select(loadCase => loadCase.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (caseNames.Length < 2)
        {
            // This test needs two distinct load cases to prove that reading
            // one case's results does not leave the second case's selection
            // stuck; the open model does not have enough cases to prove it.
            await gateway.DisconnectAsync();
            return;
        }

        var caseA = caseNames[0];
        var caseB = caseNames[1];

        // Establish an observable baseline: reading case A must restore
        // whatever selection existed before this test touched the model.
        // A "no results" outcome for the case is expected and irrelevant --
        // ApplyOutputSelection mutates shared state before that native call even
        // reports success, so the restore path still runs either way.
        await ReadIgnoringNoResults(() => gateway.ReadBaseReactionsAsync([caseA], [], CancellationToken.None));
        var baseline = await gateway.DebugCaptureOutputSelectionAsync();

        // Reading a different case, B, must leave the selection exactly at
        // the baseline again afterward -- not stuck on B.
        await ReadIgnoringNoResults(() => gateway.ReadBaseReactionsAsync([caseB], [], CancellationToken.None));
        var afterSecondRead = await gateway.DebugCaptureOutputSelectionAsync();

        Assert.Equal(baseline.Cases, afterSecondRead.Cases);
        Assert.Equal(baseline.Combinations, afterSecondRead.Combinations);

        await gateway.DisconnectAsync();
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Result_reads_restore_the_prior_selection_when_a_requested_case_does_not_exist()
    {
        // Regression: applying the requested output selection begins with a
        // deselect-all. A case name ETABS does not know makes
        // SetCaseSelectedForOutput return non-zero AFTER that deselect-all, so
        // the previous implementation -- which captured the prior selection
        // inside the selection-mutating step, before the protected block was
        // entered -- lost the snapshot and left the attached, user-owned GUI
        // session with its output selection wiped.
        await AssertSelectionSurvivesFailedRead(
            (gateway, _) => gateway.ReadBaseReactionsAsync(
                [$"__etabs_mcp_missing_case__{Guid.NewGuid():N}"], [], CancellationToken.None));
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Result_reads_restore_the_prior_selection_when_a_requested_combination_does_not_exist()
    {
        // Cases and combinations are applied by two separate ETABS calls, in
        // that order. Pairing a valid case with an unknown combination fails in
        // the second loop, i.e. after the deselect-all AND after a case has
        // already been selected -- the most partially-mutated failure state.
        await AssertSelectionSurvivesFailedRead(
            (gateway, validCase) => gateway.ReadBaseReactionsAsync(
                [validCase], [$"__etabs_mcp_missing_combo__{Guid.NewGuid():N}"], CancellationToken.None));
    }

    /// <summary>
    /// Attaches to the running user-owned instance, pins a known baseline output
    /// selection, provokes <paramref name="failingRead"/>, and proves the baseline
    /// survived exactly. The attached session's original selection is always put
    /// back, and ETABS is never closed.
    /// </summary>
    private static async Task AssertSelectionSurvivesFailedRead(
        Func<EtabsGateway, string, Task> failingRead)
    {
        var processCountBefore = Process.GetProcessesByName("ETABS").Length;
        await using var gateway = new EtabsGateway();
        var connection = await gateway.AttachAsync();
        if (string.IsNullOrWhiteSpace(connection.ModelPath))
        {
            // No model open in the attached instance; there is no selection to
            // protect. Mirrors the no-model skip used by the tests above.
            await gateway.DisconnectAsync();
            return;
        }

        var snapshot = await gateway.ReadSnapshotAsync();
        var caseNames = (snapshot.LoadCases ?? [])
            .Select(loadCase => loadCase.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (caseNames.Length == 0)
        {
            // A meaningful baseline needs at least one real case to select;
            // asserting that an empty selection stays empty would prove nothing.
            await gateway.DisconnectAsync();
            return;
        }

        // The attached engineer's own selection. Restored in the finally below.
        var originalSelection = await gateway.DebugCaptureOutputSelectionAsync();
        try
        {
            await gateway.DebugApplyOutputSelectionAsync([caseNames[0]], []);
            var initial = await gateway.DebugCaptureOutputSelectionAsync();
            Assert.NotEmpty(initial.Cases);

            // The read must fail. If ETABS ever starts accepting unknown output
            // names silently, this assertion fires and the restoration contract
            // needs re-deriving rather than the test being relaxed.
            await Assert.ThrowsAsync<EtabsMcpException>(() => failingRead(gateway, caseNames[0]));

            var afterFailure = await gateway.DebugCaptureOutputSelectionAsync();
            Assert.Equal(initial.Cases, afterFailure.Cases);
            Assert.Equal(initial.Combinations, afterFailure.Combinations);
        }
        finally
        {
            await gateway.DebugApplyOutputSelectionAsync(
                originalSelection.Cases, originalSelection.Combinations);
            await gateway.DisconnectAsync();
        }

        Assert.Equal(processCountBefore, Process.GetProcessesByName("ETABS").Length);
    }

    private static async Task ReadIgnoringNoResults(Func<Task> read)
    {
        try
        {
            await read();
        }
        catch (EtabsMcpException error) when (error.Code == ErrorCode.NoResults)
        {
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Auto_lateral_definitions_are_read_for_every_load_pattern_without_disturbing_the_model()
    {
        // Auto-lateral loads are generated from the load-pattern definition and are never
        // assigned to objects, so this is the only path that can distinguish a genuinely
        // defined seismic/wind pattern from an empty leftover. The read must also be
        // non-fatal: it runs inside ReadSnapshotAsync, which every model-read tool depends on.
        await using var gateway = new EtabsGateway();
        var connection = await gateway.AttachAsync();
        if (string.IsNullOrWhiteSpace(connection.ModelPath))
        {
            // No model open in the attached instance; there are no patterns to read.
            // Mirrors the no-model skip used by the other tests in this class.
            await gateway.DisconnectAsync();
            return;
        }

        try
        {
            var snapshot = await gateway.ReadSnapshotAsync();
            var patterns = snapshot.LoadPatterns ?? [];
            Assert.NotEmpty(patterns);

            foreach (var pattern in patterns)
            {
                var capable = EtabsGateway.AutoLateralKindFor(pattern.Type) is not null;

                // A pattern type that can never carry an auto-lateral definition must never
                // report one -- that would mean the probe dispatch ran for the wrong type.
                if (!capable)
                {
                    Assert.Null(pattern.AutoLateral);
                }

                // Where a definition IS reported, it must be well-formed: the kind must match
                // the family implied by the pattern's own type, and the code must be non-blank
                // (blank/None are normalized away by MapAutoLateral).
                if (pattern.AutoLateral is { } autoLateral)
                {
                    Assert.Equal(EtabsGateway.AutoLateralKindFor(pattern.Type), autoLateral.Kind);
                    Assert.False(string.IsNullOrWhiteSpace(autoLateral.Code));
                }
            }
        }
        finally
        {
            await gateway.DisconnectAsync();
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Disconnect_releases_the_previous_reference_so_a_subsequent_attach_is_fresh()
    {
        // Regression: attach_to_etabs kept reporting a stale/wrong model
        // after disconnect+reconnect because DisconnectAsync appeared to
        // leave a live reference behind. ReleaseApi nulls `api` and calls
        // Marshal.FinalReleaseComObject, and EnsureDisconnected throws
        // ApiCallFailed if a reference still lingers -- so a second
        // AttachAsync succeeding at all on the same gateway instance is
        // itself proof the first reference was fully released, and the
        // heartbeat going false in between proves there is no leftover
        // live connection to serve calls from.
        await using var gateway = new EtabsGateway();

        var first = await gateway.AttachAsync();
        Assert.True(await gateway.HeartbeatAsync());
        await gateway.DisconnectAsync();

        Assert.False(await gateway.HeartbeatAsync());

        var second = await gateway.AttachAsync();
        Assert.Equal(first.Version, second.Version);
        Assert.Equal(first.ModelPath, second.ModelPath);
        Assert.True(await gateway.HeartbeatAsync());

        await gateway.DisconnectAsync();
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Attach_succeeds_when_exactly_one_etabs_instance_is_running()
    {
        if (Process.GetProcessesByName("ETABS").Length != 1)
        {
            // This test only proves the single-instance path; it is
            // inapplicable (not a failure) when the developer's machine
            // happens to have more than one ETABS window open. The
            // multiple-instance path is covered separately by
            // Attach_refuses_with_multiple_etabs_instances_when_more_than_one_is_running.
            return;
        }

        await using var gateway = new EtabsGateway();
        var connection = await gateway.AttachAsync();

        Assert.StartsWith("22.", connection.Version, StringComparison.Ordinal);

        await gateway.DisconnectAsync();
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Attach_refuses_with_multiple_etabs_instances_when_more_than_one_is_running()
    {
        // Regression: with more than one ETABS.exe running, cHelper.GetObject
        // has no way to pick a specific instance (see
        // docs/wiki/etabs-v22-function-inventory.md) -- it silently attached
        // to whichever one ETABS itself considered active, which could be a
        // different user's model entirely. This must now refuse deterministically.
        //
        // This test temporarily starts one additional, server-owned ETABS
        // instance alongside whatever is already running (the Attach
        // live-test group's own precondition is ">=1 already running", see
        // tools/run-live-etabs-tests.ps1). It only ever closes the instance
        // it started, via CloseAsync, and never touches a pre-existing one.
        var processCountBefore = Process.GetProcessesByName("ETABS").Length;
        Assert.True(processCountBefore >= 1);

        await using var started = new EtabsGateway();
        await started.StartAsync();
        try
        {
            Assert.Equal(processCountBefore + 1, Process.GetProcessesByName("ETABS").Length);

            await using var attacher = new EtabsGateway();
            var thrown = await Assert.ThrowsAsync<EtabsMcpException>(() => attacher.AttachAsync());
            Assert.Equal(ErrorCode.MultipleEtabsInstances, thrown.Code);
        }
        finally
        {
            await started.CloseAsync(false);
        }

        Assert.Equal(processCountBefore, Process.GetProcessesByName("ETABS").Length);
    }
}
