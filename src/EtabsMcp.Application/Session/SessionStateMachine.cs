using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;
using System.Globalization;

namespace EtabsMcp.Application.Session;

public enum SessionInvalidationReason
{
    ModelOpened,
    ModelMutated,
    AnalysisCompleted,
    DesignCompleted,
    Disconnected,
    ConnectionLost,
    MutationUncertain
}

public sealed class SessionStateMachine
{
    internal const string FallbackRevision = "r1";
    private readonly object sync = new();

    public event Action<SessionInvalidationReason, SessionSnapshot>? StateInvalidated;

    public SessionSnapshot Snapshot { get; private set; } = new(
        SessionConnectionState.NoConnection,
        null,
        null,
        "r0",
        false);

    public void Connect(ConnectionOwnership ownership, int? processId = null, DateTimeOffset? processStartTimeUtc = null)
    {
        lock (sync)
        {
            EnsureState(SessionConnectionState.NoConnection, SessionConnectionState.ConnectionLost, SessionConnectionState.Disconnected);
            Snapshot = new(
                SessionConnectionState.Connected,
                ownership,
                null,
                "r0",
                false,
                AttachedProcessId: processId,
                AttachedProcessStartTimeUtc: processStartTimeUtc);
        }
    }

    public void OpenModel(string modelPath)
    {
        SessionSnapshot updated;
        lock (sync)
        {
            EnsureState(SessionConnectionState.Connected, SessionConnectionState.ModelOpen);
            updated = Snapshot with
            {
                State = SessionConnectionState.ModelOpen,
                ModelPath = modelPath,
                ResultsFresh = false,
                ModelInstanceId = NewModelInstanceId(),
                MutationStateUncertain = false
            };
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.ModelOpened, updated);
    }

    public void OpenUnsavedModel()
    {
        SessionSnapshot updated;
        lock (sync)
        {
            EnsureState(SessionConnectionState.Connected, SessionConnectionState.ModelOpen);
            updated = Snapshot with { State = SessionConnectionState.ModelOpen, ModelPath = null, ResultsFresh = false, ModelInstanceId = NewModelInstanceId(), MutationStateUncertain = false };
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.ModelOpened, updated);
    }

    public void MarkModelMutated(string? modelPath = null)
    {
        SessionSnapshot updated;
        lock (sync)
        {
            EnsureState(SessionConnectionState.ModelOpen);
            updated = Snapshot with
            {
                ModelPath = modelPath ?? Snapshot.ModelPath,
                ModelRevision = NextRevision(Snapshot.ModelRevision),
                ResultsFresh = false
            };
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.ModelMutated, updated);
    }

    public void MarkMutationUncertain()
    {
        SessionSnapshot updated;
        lock (sync)
        {
            updated = Snapshot with
            {
                ResultsFresh = false,
                MutationStateUncertain = true
            };
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.MutationUncertain, updated);
    }

    public void ReconcileUncertainMutation()
    {
        SessionSnapshot updated;
        lock (sync)
        {
            if (!Snapshot.MutationStateUncertain)
            {
                return;
            }

            updated = Snapshot.State == SessionConnectionState.ModelOpen
                ? Snapshot with
                {
                    ModelRevision = NextRevision(Snapshot.ModelRevision),
                    ResultsFresh = false,
                    MutationStateUncertain = false
                }
                : Snapshot with
                {
                    ResultsFresh = false,
                    MutationStateUncertain = false
                };
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.ModelMutated, updated);
    }

    /// <summary>
    /// The single revision-advance rule for the whole application. Model revisions are
    /// "r" followed by a non-negative decimal integer; anything else is treated as a lost
    /// revision and restarts the counter at <see cref="FallbackRevision"/> rather than
    /// throwing a parse exception at a caller that has already mutated the model.
    /// </summary>
    internal static string NextRevision(string? currentRevision)
    {
        if (string.IsNullOrEmpty(currentRevision)
            || currentRevision[0] != 'r'
            || !int.TryParse(currentRevision.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var current)
            || current < 0)
        {
            return FallbackRevision;
        }

        if (current == int.MaxValue)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidSessionState,
                $"Model revision '{currentRevision}' cannot be advanced further; reopen the model to reset the revision counter.");
        }

        return string.Create(CultureInfo.InvariantCulture, $"r{current + 1}");
    }

    public void StartAnalysis()
    {
        lock (sync)
        {
            if (Snapshot.State == SessionConnectionState.Connected)
            {
                throw new EtabsMcpException(ErrorCode.NoModelOpen, "No ETABS model is open.");
            }

            EnsureState(SessionConnectionState.ModelOpen);
            Snapshot = Snapshot with
            {
                State = SessionConnectionState.Analyzing,
                ResultsFresh = false,
                AnalysisGeneration = NextGeneration(Snapshot.AnalysisGeneration)
            };
        }
    }

    public void CompleteAnalysis()
    {
        SessionSnapshot updated;
        lock (sync)
        {
            EnsureState(SessionConnectionState.Analyzing);
            updated = Snapshot with { State = SessionConnectionState.ModelOpen, ResultsFresh = true };
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.AnalysisCompleted, updated);
    }

    public void FailAnalysis()
    {
        lock (sync)
        {
            EnsureState(SessionConnectionState.Analyzing);
            Snapshot = Snapshot with { State = SessionConnectionState.ModelOpen, ResultsFresh = false };
        }
    }

    public void StartDesign()
    {
        lock (sync)
        {
            if (Snapshot.State == SessionConnectionState.Connected)
            {
                throw new EtabsMcpException(ErrorCode.NoModelOpen, "No ETABS model is open.");
            }

            EnsureState(SessionConnectionState.ModelOpen);
            Snapshot = Snapshot with
            {
                State = SessionConnectionState.Designing,
                DesignGeneration = NextGeneration(Snapshot.DesignGeneration)
            };
        }
    }

    public void CompleteDesign()
    {
        SessionSnapshot updated;
        lock (sync)
        {
            EnsureState(SessionConnectionState.Designing);
            updated = Snapshot with { State = SessionConnectionState.ModelOpen };
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.DesignCompleted, updated);
    }

    public void FailDesign()
    {
        lock (sync)
        {
            EnsureState(SessionConnectionState.Designing);
            Snapshot = Snapshot with { State = SessionConnectionState.ModelOpen };
        }
    }

    public void MarkConnectionLost()
    {
        SessionSnapshot updated;
        lock (sync)
        {
            updated = new(SessionConnectionState.ConnectionLost, null, null, Snapshot.ModelRevision, false);
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.ConnectionLost, updated);
    }

    public void Disconnect()
    {
        SessionSnapshot updated;
        lock (sync)
        {
            updated = new(SessionConnectionState.Disconnected, null, null, Snapshot.ModelRevision, false);
            Snapshot = updated;
        }

        StateInvalidated?.Invoke(SessionInvalidationReason.Disconnected, updated);
    }

    private static string NewModelInstanceId() => Guid.NewGuid().ToString("N");

    private static long NextGeneration(long current)
    {
        if (current == long.MaxValue)
        {
            throw new EtabsMcpException(ErrorCode.InvalidSessionState, "The result generation cannot be advanced further; reopen the model.");
        }

        return current + 1;
    }

    private void EnsureState(params SessionConnectionState[] allowed)
    {
        if (!allowed.Contains(Snapshot.State))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidSessionState,
                $"Operation is not valid while the session is {Snapshot.State}.");
        }
    }
}
