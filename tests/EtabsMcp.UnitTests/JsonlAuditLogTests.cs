using System.Text.Json;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Domain.Auditing;

namespace EtabsMcp.UnitTests;

public sealed class JsonlAuditLogTests
{
    [Fact]
    public async Task Concurrent_records_are_appended_as_independent_parseable_JSON_lines()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-mcp-audit-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "audit.jsonl");
        try
        {
            var audit = new JsonlAuditLog(path);
            var records = Enumerable.Range(1, 10)
                .Select(index => audit.AppendAsync(new AuditRecord(
                    DateTimeOffset.UtcNow,
                    "session-1",
                    $"operation-{index}",
                    index % 2 == 0,
                    index % 2 == 0 ? null : "API_CALL_FAILED",
                    index,
                    "r0")))
                .ToArray();

            await Task.WhenAll(records);

            var lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(10, lines.Length);
            Assert.All(lines, line =>
            {
                using var document = JsonDocument.Parse(line);
                Assert.Equal("session-1", document.RootElement.GetProperty("session_id").GetString());
                Assert.Equal("r0", document.RootElement.GetProperty("model_revision").GetString());
            });
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
