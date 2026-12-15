using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

/// <summary>
/// Covers the ordering and exception-preservation contract of
/// EtabsGateway.RunWithRestoredOutputSelection -- the guard that
/// ReadWithOutputSelection delegates to.
///
/// The regression these tests lock down: the previous implementation captured
/// the prior output selection INSIDE the selection-mutating step, which ran
/// before the protected block was entered. A non-existent case or combination
/// name made ETABS return non-zero after the deselect-all had already cleared
/// the caller's selection, so the snapshot was lost and the selection was never
/// restored -- silently wiping the output selection of an attached, user-owned
/// ETABS GUI session.
///
/// These tests drive the real guard method, not a copy of it. What they cannot
/// cover is the COM-typed wiring in ReadWithOutputSelection (that
/// ApplyOutputSelection, which performs the deselect-all, is passed as the
/// `apply` step rather than folded into `capture`); that requires a live ETABS
/// instance and is asserted by
/// EtabsGatewayIntegrationTests.Result_reads_restore_the_prior_selection_when_a_requested_case_does_not_exist.
/// </summary>
public class OutputSelectionRestorationTests
{
    private static readonly EtabsGateway.OutputSelectionSnapshot Previous =
        new(["DEAD", "LIVE"], ["COMB1"]);

    [Fact]
    public void Capture_runs_before_the_selection_mutation()
    {
        var calls = new List<string>();

        EtabsGateway.RunWithRestoredOutputSelection(
            () => { calls.Add("capture"); return Previous; },
            () => calls.Add("apply"),
            () => { calls.Add("read"); return 0; },
            _ => calls.Add("restore"));

        Assert.Equal(new[] { "capture", "apply", "read", "restore" }, calls);
    }

    [Fact]
    public void Restore_runs_when_applying_the_requested_selection_fails()
    {
        var calls = new List<string>();
        EtabsGateway.OutputSelectionSnapshot? restored = null;
        var applyFailure = new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            "ETABS function Results.Setup.SetCaseSelectedForOutput failed with return code 1.");

        var thrown = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.RunWithRestoredOutputSelection<int>(
                () => { calls.Add("capture"); return Previous; },
                () => { calls.Add("apply"); throw applyFailure; },
                () => { calls.Add("read"); return 0; },
                snapshot => { calls.Add("restore"); restored = snapshot; }));

        // The read must never happen, and the restore must happen anyway.
        Assert.Equal(new[] { "capture", "apply", "restore" }, calls);
        Assert.Same(applyFailure, thrown);
        Assert.Equal(ErrorCode.ApiCallFailed, thrown.Code);
        Assert.Same(Previous, restored);
    }

    [Fact]
    public void Restore_receives_the_snapshot_captured_before_any_mutation()
    {
        EtabsGateway.OutputSelectionSnapshot? restored = null;

        EtabsGateway.RunWithRestoredOutputSelection(
            () => Previous,
            () => { },
            () => 0,
            snapshot => restored = snapshot);

        Assert.NotNull(restored);
        Assert.Equal(Previous.Cases, restored.Cases);
        Assert.Equal(Previous.Combinations, restored.Combinations);
    }

    [Fact]
    public void Restore_runs_when_the_reader_fails()
    {
        var calls = new List<string>();
        var readFailure = new EtabsMcpException(ErrorCode.NoResults, "No applicable records.");

        var thrown = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.RunWithRestoredOutputSelection<int>(
                () => Previous,
                () => calls.Add("apply"),
                () => throw readFailure,
                _ => calls.Add("restore")));

        Assert.Equal(new[] { "apply", "restore" }, calls);
        Assert.Same(readFailure, thrown);
    }

    [Fact]
    public void Restore_runs_on_the_success_path()
    {
        var restoreCount = 0;

        var value = EtabsGateway.RunWithRestoredOutputSelection(
            () => Previous,
            () => { },
            () => 42,
            _ => restoreCount++);

        Assert.Equal(42, value);
        Assert.Equal(1, restoreCount);
    }

    [Fact]
    public void A_failed_restore_does_not_hide_the_primary_apply_failure()
    {
        var applyFailure = new EtabsMcpException(ErrorCode.ApiCallFailed, "primary apply failure");
        var restoreFailure = new EtabsMcpException(ErrorCode.OperationTimeout, "restore failure");

        var thrown = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.RunWithRestoredOutputSelection<int>(
                () => Previous,
                () => throw applyFailure,
                () => 0,
                _ => throw restoreFailure));

        // The primary failure's code wins, its message is retained, and both
        // exceptions remain reachable through the inner AggregateException.
        Assert.Equal(ErrorCode.ApiCallFailed, thrown.Code);
        Assert.Contains("primary apply failure", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("restore failure", thrown.Message, StringComparison.Ordinal);
        var aggregate = Assert.IsType<AggregateException>(thrown.InnerException);
        Assert.Collection(
            aggregate.InnerExceptions,
            first => Assert.Same(applyFailure, first),
            second => Assert.Same(restoreFailure, second));
    }

    [Fact]
    public void A_failed_restore_does_not_hide_the_primary_read_failure()
    {
        var readFailure = new EtabsMcpException(ErrorCode.NoResults, "primary read failure");
        var restoreFailure = new InvalidOperationException("restore failure");

        var thrown = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.RunWithRestoredOutputSelection<int>(
                () => Previous,
                () => { },
                () => throw readFailure,
                _ => throw restoreFailure));

        Assert.Equal(ErrorCode.NoResults, thrown.Code);
        Assert.Contains("primary read failure", thrown.Message, StringComparison.Ordinal);
        var aggregate = Assert.IsType<AggregateException>(thrown.InnerException);
        Assert.Same(readFailure, aggregate.InnerExceptions[0]);
    }

    [Fact]
    public void A_non_etabs_primary_failure_is_reported_as_an_api_call_failure()
    {
        var primary = new InvalidOperationException("primary failure");

        var thrown = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.RunWithRestoredOutputSelection<int>(
                () => Previous,
                () => { },
                () => throw primary,
                _ => throw new InvalidOperationException("restore failure")));

        Assert.Equal(ErrorCode.ApiCallFailed, thrown.Code);
        var aggregate = Assert.IsType<AggregateException>(thrown.InnerException);
        Assert.Same(primary, aggregate.InnerExceptions[0]);
    }

    [Fact]
    public void A_failed_restore_surfaces_unchanged_when_nothing_else_failed()
    {
        var restoreFailure = new EtabsMcpException(ErrorCode.ApiCallFailed, "restore failure");

        var thrown = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.RunWithRestoredOutputSelection(
                () => Previous,
                () => { },
                () => 0,
                _ => throw restoreFailure));

        // No primary failure to preserve, so the restore failure must not be
        // wrapped in a composite "... also failed" error.
        Assert.Same(restoreFailure, thrown);
        Assert.Null(thrown.InnerException);
    }
}
