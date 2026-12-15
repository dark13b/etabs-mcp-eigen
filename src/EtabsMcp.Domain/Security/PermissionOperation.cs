namespace EtabsMcp.Domain.Security;

public enum PermissionOperation
{
    ReadStatus,
    AttachEtabs,
    Disconnect,
    ReadAnalysisResults,
    StartEtabs,
    CloseServerOwnedEtabs,
    CloseAttachedEtabs,
    OpenModelOnServerOwned,
    OpenModelOnAttached,
    RunAnalysis,
    EditModel
}
