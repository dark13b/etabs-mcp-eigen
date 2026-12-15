using System.Text.Json;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Contracts;

namespace EtabsMcp.Application.Auditing;

public sealed class JsonlAuditLog : IAuditLog
{
    private readonly string path;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly JsonSerializerOptions jsonOptions = ToolJson.CreateOptions();

    public JsonlAuditLog(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Audit log path must be absolute.", nameof(path));
        }

        this.path = Path.GetFullPath(path);
    }

    public async Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Audit log path has no parent directory.");
        Directory.CreateDirectory(directory);
        var sanitized = AuditTelemetrySanitizer.Sanitize(record);
        var line = JsonSerializer.Serialize(sanitized, jsonOptions) + Environment.NewLine;

        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(path, line, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }
}
