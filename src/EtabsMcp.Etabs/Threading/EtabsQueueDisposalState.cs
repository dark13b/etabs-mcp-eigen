namespace EtabsMcp.Etabs.Threading;

public enum QueueDisposalOutcome
{
    NotDisposed = 0,
    Clean = 1,
    WorkerStillBlockedInCom = 2
}

public sealed record QueueDisposalDiagnostics(
    QueueDisposalOutcome Outcome,
    int CancelledQueuedItems,
    WorkItemState? ActiveItemState);
