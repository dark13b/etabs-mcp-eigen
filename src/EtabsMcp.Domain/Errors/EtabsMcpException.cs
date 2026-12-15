namespace EtabsMcp.Domain.Errors;

public sealed class EtabsMcpException(ErrorCode code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public ErrorCode Code { get; } = code;
}
