using System.Text.Json;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class SessionStateMachineTests
{
    [Fact]
    public void Lifecycle_tracks_connection_model_and_analysis_without_skipping_states()
    {
        var session = new SessionStateMachine();

        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\building.edb");
        session.StartAnalysis();
        session.CompleteAnalysis();

        Assert.Equal(SessionConnectionState.ModelOpen, session.Snapshot.State);
        Assert.Equal(ConnectionOwnership.StartedByServer, session.Snapshot.Ownership);
        Assert.Equal(@"C:\Models\building.edb", session.Snapshot.ModelPath);
        Assert.True(session.Snapshot.ResultsFresh);
        Assert.Equal("r0", session.Snapshot.ModelRevision);
        Assert.Equal(1, session.Snapshot.AnalysisGeneration);
    }

    [Fact]
    public void Analysis_without_an_open_model_is_rejected_before_any_gateway_call()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);

        var error = Assert.Throws<EtabsMcpException>(session.StartAnalysis);

        Assert.Equal(ErrorCode.NoModelOpen, error.Code);
    }

    [Fact]
    public void Connection_loss_clears_model_identity_and_freshness()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\building.edb");

        session.MarkConnectionLost();

        Assert.Equal(SessionConnectionState.ConnectionLost, session.Snapshot.State);
        Assert.Null(session.Snapshot.ModelPath);
        Assert.False(session.Snapshot.ResultsFresh);
    }

    [Theory]
    [InlineData("r0", "r1")]
    [InlineData("r1", "r2")]
    [InlineData("r9", "r10")]
    [InlineData("r99", "r100")]
    [InlineData("r2147483646", "r2147483647")]
    public void Next_revision_advances_a_well_formed_revision_by_one(string current, string expected) =>
        Assert.Equal(expected, SessionStateMachine.NextRevision(current));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("r")]
    [InlineData("rubbish")]
    [InlineData("r1.5")]
    [InlineData("r 1")]
    [InlineData("1")]
    [InlineData("R1")]
    [InlineData("revision1")]
    [InlineData("r-5")]
    [InlineData("r+5")]
    [InlineData("r99999999999")]
    public void Next_revision_falls_back_consistently_for_unusable_revisions(string? current) =>
        Assert.Equal("r1", SessionStateMachine.NextRevision(current));

    [Fact]
    public void Next_revision_reports_a_controlled_error_instead_of_overflowing()
    {
        var error = Assert.Throws<EtabsMcpException>(() => SessionStateMachine.NextRevision("r2147483647"));

        Assert.Equal(ErrorCode.InvalidSessionState, error.Code);
    }

    [Fact]
    public void Mark_model_mutated_uses_the_shared_revision_rule()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\building.edb");

        session.MarkModelMutated();
        session.MarkModelMutated();

        Assert.Equal(SessionStateMachine.NextRevision("r1"), session.Snapshot.ModelRevision);
        Assert.Equal("r2", session.Snapshot.ModelRevision);
    }

    [Fact]
    public void Analysis_generation_advances_at_each_attempt_and_failed_runs_do_not_revalidate_results()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\building.edb");

        session.StartAnalysis();
        Assert.Equal(1, session.Snapshot.AnalysisGeneration);
        session.CompleteAnalysis();
        Assert.True(session.Snapshot.ResultsFresh);

        session.StartAnalysis();
        Assert.Equal(2, session.Snapshot.AnalysisGeneration);
        Assert.False(session.Snapshot.ResultsFresh);
        session.FailAnalysis();
        Assert.Equal(2, session.Snapshot.AnalysisGeneration);
        Assert.False(session.Snapshot.ResultsFresh);
    }

    [Fact]
    public void Design_generation_advances_at_each_attempt_and_failed_runs_keep_the_new_generation()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\building.edb");

        session.StartDesign();
        Assert.Equal(1, session.Snapshot.DesignGeneration);
        session.FailDesign();

        session.StartDesign();
        Assert.Equal(2, session.Snapshot.DesignGeneration);
        session.CompleteDesign();
        Assert.Equal(2, session.Snapshot.DesignGeneration);
    }

    [Fact]
    public void Internal_generations_do_not_change_the_existing_session_snapshot_wire_shape()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\building.edb");
        session.StartAnalysis();

        var json = JsonSerializer.Serialize(session.Snapshot);

        Assert.DoesNotContain("AnalysisGeneration", json);
        Assert.DoesNotContain("DesignGeneration", json);
    }
}
