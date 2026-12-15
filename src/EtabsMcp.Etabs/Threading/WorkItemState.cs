namespace EtabsMcp.Etabs.Threading;

public enum WorkItemState
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    CancelledBeforeExecution = 4,
    ExpiredBeforeExecution = 5,
    RunningCallerAbandoned = 6,
    UnknownCompletion = 7
}

public enum EtabsOperationKind
{
    ReadOnly = 0,
    Mutating = 1,
    Lifecycle = 2
}
