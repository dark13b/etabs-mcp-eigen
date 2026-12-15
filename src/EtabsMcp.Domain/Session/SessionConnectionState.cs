namespace EtabsMcp.Domain.Session;

public enum SessionConnectionState
{
    NoConnection,
    Connected,
    ModelOpen,
    Analyzing,
    Designing,
    ConnectionLost,
    Disconnected
}
