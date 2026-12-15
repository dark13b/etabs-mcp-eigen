namespace EtabsMcp.Application.Configuration;

/// <summary>
/// Controls which COM / OAPI retrieval strategy <c>EtabsGateway</c> uses for
/// geometry readers (<c>list_points</c>, <c>list_restraints</c>, <c>list_frames</c>,
/// <c>list_areas</c>) to support both maximum performance and controlled A/B/C/D benchmarking.
/// </summary>
public enum EtabsReadStrategy
{
    /// <summary>Strategy A: Existing targeted per-object OAPI calls (authoritative parity baseline).</summary>
    Targeted = 0,

    /// <summary>Strategy B: Native bulk OAPI calls only; fails closed if required fields are unavailable.</summary>
    BulkNative = 1,

    /// <summary>Strategy C: <c>cDatabaseTables.GetTableForDisplayArray</c> readers only; fails closed on schema/parse mismatch.</summary>
    DatabaseTables = 2,

    /// <summary>Strategy D (default): Bulk native OAPI + O(1) table or targeted supplement ONLY for missing fields.</summary>
    Hybrid = 3
}

public static class EtabsReadStrategyResolver
{
    public const EtabsReadStrategy Default = EtabsReadStrategy.Hybrid;
    public const string EnvVar = "ETABS_MCP_READ_STRATEGY";
    public const string ConfigEnvVar = "EtabsMcp__ReadStrategy";

    public static EtabsReadStrategy Resolve(EtabsReadStrategy? configured = null)
    {
        if (configured.HasValue)
        {
            if (!Enum.IsDefined(configured.Value))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(configured),
                    $"Unknown ETABS read strategy: {configured.Value}.");
            }

            return configured.Value;
        }

        var envText = Environment.GetEnvironmentVariable(ConfigEnvVar)
            ?? Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(envText))
        {
            return Default;
        }

        return Parse(envText, EnvVar);
    }

    public static EtabsReadStrategy Parse(string text, string sourceName = "ReadStrategy")
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentOutOfRangeException(
                nameof(text),
                $"{sourceName} must be one of: Targeted, BulkNative, DatabaseTables, Hybrid.");
        }

        var normalized = text.Trim().Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal);

        if (Enum.TryParse<EtabsReadStrategy>(normalized, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        throw new ArgumentOutOfRangeException(
            nameof(text),
            $"'{sourceName}' value '{text}' is invalid. Supported values: Targeted, BulkNative, DatabaseTables, Hybrid.");
    }

    public static string ToTelemetryToken(EtabsReadStrategy strategy) => strategy switch
    {
        EtabsReadStrategy.Targeted => "targeted",
        EtabsReadStrategy.BulkNative => "bulk_native",
        EtabsReadStrategy.DatabaseTables => "database_tables",
        EtabsReadStrategy.Hybrid => "hybrid",
        _ => "unknown"
    };
}
