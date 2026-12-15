using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace EtabsMcpBenchmark;

internal sealed class StdioJsonRpcSession : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StreamWriter _stdin;
    private readonly StreamReader _stdout;
    private readonly Task _stderrDrain;
    private readonly Stopwatch _startupStopwatch;
    private readonly AuditLogReader? _auditReader;
    private int _nextId;

    public Process Process => _process;
    public string? AuditLogPath { get; }

    private StdioJsonRpcSession(Process process, Stopwatch startupStopwatch, string? auditLogPath)
    {
        _process = process;
        _startupStopwatch = startupStopwatch;
        AuditLogPath = auditLogPath;
        _auditReader = string.IsNullOrWhiteSpace(auditLogPath) ? null : new AuditLogReader(auditLogPath);
        _stdin = process.StandardInput;
        _stdout = process.StandardOutput;
        _stderrDrain = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is not null)
            {
            }
        });
    }

    public static StdioJsonRpcSession Start(
        string serverPath,
        string? operatingMode = null,
        string? catalogProfile = null,
        string? auditLogPath = null,
        string? allowlistedRoot = null,
        string? readStrategy = null)
    {
        var fullServerPath = Path.GetFullPath(serverPath);
        var isDll = fullServerPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo
        {
            FileName = isDll ? "dotnet" : fullServerPath,
            WorkingDirectory = Path.GetDirectoryName(fullServerPath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        if (isDll)
        {
            psi.ArgumentList.Add(fullServerPath);
        }

        if (!string.IsNullOrWhiteSpace(operatingMode))
        {
            psi.Environment["EtabsMcp__Mode"] = operatingMode;
        }

        if (!string.IsNullOrWhiteSpace(catalogProfile))
        {
            psi.Environment["EtabsMcp__CatalogProfile"] = catalogProfile;
            psi.Environment["ETABS_MCP_CATALOG_PROFILE"] = catalogProfile;
        }

        if (!string.IsNullOrWhiteSpace(readStrategy))
        {
            psi.Environment["EtabsMcp__ReadStrategy"] = readStrategy;
            psi.Environment["ETABS_MCP_READ_STRATEGY"] = readStrategy;
        }

        if (!string.IsNullOrWhiteSpace(auditLogPath))
        {
            var fullAudit = Path.GetFullPath(auditLogPath);
            var dir = Path.GetDirectoryName(fullAudit);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            psi.Environment["EtabsMcp__AuditLogPath"] = fullAudit;
        }

        if (!string.IsNullOrWhiteSpace(allowlistedRoot))
        {
            var fullRoot = Path.GetFullPath(allowlistedRoot);
            Directory.CreateDirectory(fullRoot);
            psi.Environment["EtabsMcp__AllowlistedRoots__0"] = fullRoot;
        }

        var startupSw = Stopwatch.StartNew();
        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start server process: {fullServerPath}");
        return new StdioJsonRpcSession(process, startupSw, auditLogPath);
    }

    public ProcessResourceSnapshot SampleResources() => BenchmarkStats.SampleProcess(_process);

    public async Task<InitializeCapture> InitializeAsync()
    {
        var (wireJson, resultRawJson, _) = await SendRequestAsync("initialize", new
        {
            protocolVersion = "2025-11-25",
            capabilities = new { },
            clientInfo = new { name = "EtabsMcpBenchmark", version = "2.0.0" }
        });
        _startupStopwatch.Stop();

        var initResult = JsonSerializer.Deserialize<InitializeResult>(resultRawJson, McpJsonUtilities.DefaultOptions)
            ?? throw new InvalidOperationException("Server returned null initialize result.");

        await SendNotificationAsync("notifications/initialized", new { });
        return new InitializeCapture(initResult, wireJson, resultRawJson, _startupStopwatch.Elapsed.TotalMilliseconds);
    }

    public async Task<ListToolsCapture> ListToolsAsync()
    {
        var (wireJson, resultRawJson, elapsedMs) = await SendRequestAsync("tools/list", new { });
        var result = JsonSerializer.Deserialize<ListToolsResult>(resultRawJson, McpJsonUtilities.DefaultOptions)
            ?? throw new InvalidOperationException("Server returned null tools/list result.");
        return new ListToolsCapture(result, wireJson, resultRawJson, elapsedMs);
    }

    public async Task<ToolCallCapture> CallToolAsync(string toolName, Dictionary<string, object?>? arguments = null)
    {
        var (wireJson, resultRawJson, elapsedMs) = await SendRequestAsync("tools/call", new
        {
            name = toolName,
            arguments = arguments ?? new Dictionary<string, object?>()
        });

        var callResult = JsonSerializer.Deserialize<CallToolResult>(resultRawJson, McpJsonUtilities.DefaultOptions)
            ?? throw new InvalidOperationException($"Server returned null CallToolResult for '{toolName}'.");

        var textBlocks = callResult.Content?.OfType<TextContentBlock>().Select(block => block.Text).ToArray() ?? [];
        var modelVisibleText = textBlocks.Length switch
        {
            0 => string.Empty,
            1 => textBlocks[0],
            _ => string.Join("\n", textBlocks)
        };

        long? metaDurationMs = null;
        string? metaSessionId = null;
        string? metaModelRevision = null;
        string? metaUnitsSystem = null;

        if (callResult.Meta is JsonObject metaRoot
            && metaRoot["com.github.dark13b/etabs-mcp"] is JsonObject ext)
        {
            if (ext["duration_ms"] is JsonValue dVal && dVal.TryGetValue<long>(out var dur)) metaDurationMs = dur;
            if (ext["session_id"] is JsonValue sVal && sVal.TryGetValue<string>(out var sid)) metaSessionId = sid;
            if (ext["model_revision"] is JsonValue rVal) metaModelRevision = rVal.ToString();
            if (ext["units_system"] is JsonValue uVal && uVal.TryGetValue<string>(out var units)) metaUnitsSystem = units;
        }

        var audit = _auditReader?.ReadLatestForOperation(toolName);

        return new ToolCallCapture(
            callResult,
            wireJson,
            modelVisibleText,
            metaDurationMs,
            metaSessionId,
            metaModelRevision,
            metaUnitsSystem,
            elapsedMs,
            audit);
    }

    private async Task<(string WireJson, string ResultRawJson, double ElapsedMs)> SendRequestAsync(string method, object parameters)
    {
        var id = Interlocked.Increment(ref _nextId);
        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params = parameters
        });

        var sw = Stopwatch.StartNew();
        await _stdin.WriteLineAsync(payload);
        await _stdin.FlushAsync();

        while (true)
        {
            var line = await _stdout.ReadLineAsync()
                ?? throw new EndOfStreamException($"MCP server closed stdout while waiting for response to '{method}' (id={id}).");
            if (string.IsNullOrWhiteSpace(line)) continue;

            using var doc = JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("id", out var idProp)
                || idProp.ValueKind != JsonValueKind.Number
                || idProp.GetInt32() != id)
            {
                continue;
            }

            sw.Stop();
            if (doc.RootElement.TryGetProperty("error", out var errProp))
            {
                throw new InvalidOperationException($"JSON-RPC error for '{method}': {errProp.GetRawText()}");
            }

            if (!doc.RootElement.TryGetProperty("result", out var resultProp))
            {
                throw new InvalidOperationException($"JSON-RPC response for '{method}' missing 'result': {line}");
            }

            return (line, resultProp.GetRawText(), sw.Elapsed.TotalMilliseconds);
        }
    }

    private async Task SendNotificationAsync(string method, object parameters)
    {
        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method,
            @params = parameters
        });
        await _stdin.WriteLineAsync(payload);
        await _stdin.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _stdin.Close();
        }
        catch
        {
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _process.WaitForExitAsync(cts.Token);
        }
        catch
        {
            try { _process.Kill(entireProcessTree: true); } catch { }
        }

        try { await _stderrDrain.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        _process.Dispose();
    }
}
