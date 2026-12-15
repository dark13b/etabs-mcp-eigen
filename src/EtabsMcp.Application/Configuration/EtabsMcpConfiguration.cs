using System.Globalization;
using EtabsMcp.Domain.Security;
using EtabsMcp.Application.Results;

namespace EtabsMcp.Application.Configuration;

public enum CatalogProfile
{
    LegacyFull,
    ModeFiltered,
    Optimized,
    CompactWorkflow
}

public sealed record EtabsMcpConfiguration(
    OperatingMode Mode,
    IReadOnlyList<string> AllowlistedRoots,
    string AuditLogPath,
    int MaxStructuredResponseBytes,
    int MaxNativeResultRows,
    TimeSpan ResultStoreTtl,
    int MaxResultStoreEntries,
    long MaxResultStoreSerializedBytes,
    long MaxSingleStoredResultSerializedBytes,
    int MaxModelVisibleResponseBytes = EtabsMcpConfiguration.DefaultMaxModelVisibleResponseBytes,
    CatalogProfile CatalogProfile = EtabsMcpConfiguration.DefaultCatalogProfile,
    EtabsReadStrategy ReadStrategy = EtabsReadStrategyResolver.Default,
    string? ApprovalDirectory = null)
{
    public const int DefaultMaxStructuredResponseBytes = 1_000_000;
    public const int MinimumMaxStructuredResponseBytes = 1_024;
    public const int DefaultMaxModelVisibleResponseBytes = 65_536;
    public const int MinimumMaxModelVisibleResponseBytes = MinimumMaxStructuredResponseBytes;
    public const string MaxModelVisibleResponseBytesEnvVar = "ETABS_MCP_MAX_MODEL_VISIBLE_RESPONSE_BYTES";
    public const string MaxModelVisibleResponseBytesConfigEnvVar = "EtabsMcp__MaxModelVisibleResponseBytes";
    public const CatalogProfile DefaultCatalogProfile = CatalogProfile.LegacyFull;
    public const string CatalogProfileEnvVar = "ETABS_MCP_CATALOG_PROFILE";
    public const string CatalogProfileConfigEnvVar = "EtabsMcp__CatalogProfile";
    public const int DefaultMaxNativeResultRows = 10_000;
    public const int MinimumMaxNativeResultRows = 1;
    public static readonly TimeSpan DefaultResultStoreTtl = ResultStoreOptions.Default.Ttl;
    public const int DefaultMaxResultStoreEntries = 64;
    public const long DefaultMaxResultStoreSerializedBytes = 64L * 1024 * 1024;
    public const long DefaultMaxSingleStoredResultSerializedBytes = 16L * 1024 * 1024;

    public static EtabsMcpConfiguration Create(
        OperatingMode mode,
        IEnumerable<string> allowlistedRoots,
        string auditLogPath,
        int maxStructuredResponseBytes = DefaultMaxStructuredResponseBytes,
        int maxNativeResultRows = DefaultMaxNativeResultRows,
        TimeSpan? resultStoreTtl = null,
        int maxResultStoreEntries = DefaultMaxResultStoreEntries,
        long maxResultStoreSerializedBytes = DefaultMaxResultStoreSerializedBytes,
        long maxSingleStoredResultSerializedBytes = DefaultMaxSingleStoredResultSerializedBytes,
        int? maxModelVisibleResponseBytes = null,
        CatalogProfile? catalogProfile = null,
        EtabsReadStrategy? readStrategy = null,
        string? approvalDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(allowlistedRoots);
        var roots = allowlistedRoots.Select(CanonicalizeAbsolute)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (roots.Length == 0)
        {
            throw new ArgumentException("At least one allowlisted root is required.", nameof(allowlistedRoots));
        }

        if (string.IsNullOrWhiteSpace(auditLogPath) || !Path.IsPathFullyQualified(auditLogPath))
        {
            throw new ArgumentException("The audit log path must be absolute.", nameof(auditLogPath));
        }

        var canonicalAuditPath = Path.GetFullPath(auditLogPath);
        if (!string.Equals(Path.GetExtension(canonicalAuditPath), ".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The audit log path must use the .jsonl extension.", nameof(auditLogPath));
        }

        if (maxStructuredResponseBytes < MinimumMaxStructuredResponseBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxStructuredResponseBytes),
                $"The structured response byte limit must be at least {MinimumMaxStructuredResponseBytes} bytes.");
        }

        if (maxNativeResultRows < MinimumMaxNativeResultRows)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxNativeResultRows),
                $"The native result row limit must be at least {MinimumMaxNativeResultRows}.");
        }

        var resultStoreOptions = new ResultStoreOptions(
            resultStoreTtl ?? DefaultResultStoreTtl,
            maxResultStoreEntries,
            maxResultStoreSerializedBytes,
            maxSingleStoredResultSerializedBytes);
        resultStoreOptions.Validate();

        var resolvedMaxModelVisibleResponseBytes = ResolveMaxModelVisibleResponseBytes(
            maxModelVisibleResponseBytes,
            maxStructuredResponseBytes);
        var resolvedCatalogProfile = ResolveCatalogProfile(catalogProfile);
        var resolvedReadStrategy = EtabsReadStrategyResolver.Resolve(readStrategy);

        var resolvedApprovalDirectory = string.IsNullOrWhiteSpace(approvalDirectory)
            ? Path.Combine(Path.GetDirectoryName(canonicalAuditPath)!, "approvals")
            : CanonicalizeAbsolute(approvalDirectory);

        return new(
            mode,
            roots,
            canonicalAuditPath,
            maxStructuredResponseBytes,
            maxNativeResultRows,
            resultStoreOptions.Ttl,
            resultStoreOptions.MaxEntries,
            resultStoreOptions.MaxSerializedBytes,
            resultStoreOptions.MaxSingleSerializedBytes,
            resolvedMaxModelVisibleResponseBytes,
            resolvedCatalogProfile,
            resolvedReadStrategy,
            resolvedApprovalDirectory);
    }

    private static CatalogProfile ResolveCatalogProfile(CatalogProfile? configured)
    {
        if (configured.HasValue)
        {
            if (!Enum.IsDefined(configured.Value))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(configured),
                    $"Unknown catalog profile: {configured.Value}.");
            }

            return configured.Value;
        }

        var envText = Environment.GetEnvironmentVariable(CatalogProfileConfigEnvVar)
            ?? Environment.GetEnvironmentVariable(CatalogProfileEnvVar);
        if (string.IsNullOrWhiteSpace(envText))
        {
            return DefaultCatalogProfile;
        }

        if (!Enum.TryParse<CatalogProfile>(envText.Trim(), ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
        {
            throw new ArgumentOutOfRangeException(
                nameof(configured),
                $"Environment variable '{CatalogProfileEnvVar}' must be one of: LegacyFull, ModeFiltered, Optimized, CompactWorkflow.");
        }

        return parsed;
    }

    private static int ResolveMaxModelVisibleResponseBytes(int? configured, int maxStructuredResponseBytes)
    {
        int value;
        if (configured.HasValue)
        {
            value = configured.Value;
        }
        else
        {
            var envText = Environment.GetEnvironmentVariable(MaxModelVisibleResponseBytesConfigEnvVar)
                ?? Environment.GetEnvironmentVariable(MaxModelVisibleResponseBytesEnvVar);
            if (!string.IsNullOrWhiteSpace(envText))
            {
                if (!int.TryParse(envText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(configured),
                        $"Environment variable '{MaxModelVisibleResponseBytesEnvVar}' must be a valid integer.");
                }
            }
            else
            {
                value = Math.Min(DefaultMaxModelVisibleResponseBytes, maxStructuredResponseBytes);
            }
        }

        if (value < MinimumMaxModelVisibleResponseBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(configured),
                $"The model-visible response byte budget must be at least {MinimumMaxModelVisibleResponseBytes} bytes.");
        }

        if (value > maxStructuredResponseBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(configured),
                $"The model-visible response byte budget ({value}) cannot exceed MaxStructuredResponseBytes ({maxStructuredResponseBytes}).");
        }

        return value;
    }

    public ResultStoreOptions ResultStoreOptions => new(
        ResultStoreTtl,
        MaxResultStoreEntries,
        MaxResultStoreSerializedBytes,
        MaxSingleStoredResultSerializedBytes);

    private static string CanonicalizeAbsolute(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Allowlisted roots must be absolute paths.", nameof(path));
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}

public static class ToolCatalogPolicy
{
    private static readonly IReadOnlyDictionary<string, OperatingMode> MinimumModeByTool =
        new Dictionary<string, OperatingMode>(StringComparer.Ordinal)
        {
            // Connection & session lifecycle
            ["get_etabs_status"] = OperatingMode.InspectOnly,
            ["get_session_info"] = OperatingMode.InspectOnly,
            ["attach_to_etabs"] = OperatingMode.InspectOnly,
            ["disconnect"] = OperatingMode.InspectOnly,
            ["start_etabs"] = OperatingMode.Analysis,
            ["open_model"] = OperatingMode.Analysis,
            ["prepare_close_etabs"] = OperatingMode.Analysis,
            ["close_etabs"] = OperatingMode.Analysis,

            // Model read / inspection
            ["get_model_summary"] = OperatingMode.InspectOnly,
            ["get_file_info"] = OperatingMode.InspectOnly,
            ["get_units"] = OperatingMode.InspectOnly,
            ["list_stories"] = OperatingMode.InspectOnly,
            ["list_points"] = OperatingMode.InspectOnly,
            ["list_restraints"] = OperatingMode.InspectOnly,
            ["list_frames"] = OperatingMode.InspectOnly,
            ["list_frame_sections"] = OperatingMode.InspectOnly,
            ["list_load_patterns"] = OperatingMode.InspectOnly,
            ["list_auto_lateral_definitions"] = OperatingMode.InspectOnly,
            ["list_materials"] = OperatingMode.InspectOnly,
            ["list_load_cases"] = OperatingMode.InspectOnly,
            ["list_load_combos"] = OperatingMode.InspectOnly,
            ["list_groups"] = OperatingMode.InspectOnly,
            ["list_diaphragms"] = OperatingMode.InspectOnly,
            ["list_pier_labels"] = OperatingMode.InspectOnly,
            ["list_spandrel_labels"] = OperatingMode.InspectOnly,
            ["list_grid_systems"] = OperatingMode.InspectOnly,
            ["list_areas"] = OperatingMode.InspectOnly,
            ["list_links"] = OperatingMode.InspectOnly,
            ["list_slab_sections"] = OperatingMode.InspectOnly,
            ["list_wall_sections"] = OperatingMode.InspectOnly,
            ["list_link_properties"] = OperatingMode.InspectOnly,
            ["get_mass_source"] = OperatingMode.InspectOnly,
            ["get_design_preferences"] = OperatingMode.InspectOnly,
            ["get_object_details"] = OperatingMode.InspectOnly,
            ["list_load_assignments"] = OperatingMode.InspectOnly,

            // Analysis & design execution
            ["validate_model"] = OperatingMode.InspectOnly,
            ["get_analysis_status"] = OperatingMode.InspectOnly,
            ["get_design_status"] = OperatingMode.InspectOnly,
            ["run_analysis"] = OperatingMode.Analysis,
            ["run_design"] = OperatingMode.Analysis,
            ["cancel_analysis"] = OperatingMode.Analysis,

            // Analysis & design results + result handles
            ["get_base_reactions"] = OperatingMode.Analysis,
            ["get_joint_displacements"] = OperatingMode.Analysis,
            ["get_joint_reactions"] = OperatingMode.Analysis,
            ["get_frame_forces"] = OperatingMode.Analysis,
            ["get_area_forces"] = OperatingMode.Analysis,
            ["get_shell_stresses"] = OperatingMode.Analysis,
            ["get_pier_forces"] = OperatingMode.Analysis,
            ["get_spandrel_forces"] = OperatingMode.Analysis,
            ["get_story_drifts"] = OperatingMode.Analysis,
            ["get_modal_participation"] = OperatingMode.Analysis,
            ["get_steel_design_summary"] = OperatingMode.Analysis,
            ["get_concrete_beam_design_summary"] = OperatingMode.Analysis,
            ["get_concrete_column_design_summary"] = OperatingMode.Analysis,
            ["get_result_page"] = OperatingMode.Analysis,

            // Model editing (create_model sessions)
            ["create_model"] = OperatingMode.EditWithConfirmation,
            ["create_model_batch"] = OperatingMode.EditWithConfirmation,
            ["add_material"] = OperatingMode.EditWithConfirmation,
            ["add_frame_section"] = OperatingMode.EditWithConfirmation,
            ["add_slab_section"] = OperatingMode.EditWithConfirmation,
            ["add_wall_section"] = OperatingMode.EditWithConfirmation,
            ["add_point"] = OperatingMode.EditWithConfirmation,
            ["add_frame"] = OperatingMode.EditWithConfirmation,
            ["add_area"] = OperatingMode.EditWithConfirmation,
            ["add_diaphragm"] = OperatingMode.EditWithConfirmation,
            ["add_pier_label"] = OperatingMode.EditWithConfirmation,
            ["add_spandrel_label"] = OperatingMode.EditWithConfirmation,
            ["assign_diaphragm"] = OperatingMode.EditWithConfirmation,
            ["assign_pier_label"] = OperatingMode.EditWithConfirmation,
            ["assign_spandrel_label"] = OperatingMode.EditWithConfirmation,
            ["assign_restraint"] = OperatingMode.EditWithConfirmation,
            ["add_load_pattern"] = OperatingMode.EditWithConfirmation,
            ["add_grid_system"] = OperatingMode.EditWithConfirmation,
            ["add_stories"] = OperatingMode.EditWithConfirmation,
            ["add_load_case"] = OperatingMode.EditWithConfirmation,
            ["add_load_combo"] = OperatingMode.EditWithConfirmation,
            ["set_mass_source"] = OperatingMode.EditWithConfirmation,
            ["assign_load"] = OperatingMode.EditWithConfirmation,
            ["save_model_as"] = OperatingMode.EditWithConfirmation,

            // Change-set workflow (existing models)
            ["preview_change_set"] = OperatingMode.EditWithConfirmation,
            ["apply_change_set"] = OperatingMode.EditWithConfirmation,
            ["restore_backup"] = OperatingMode.EditWithConfirmation,

            // Phase III CompactWorkflow consolidated typed query tools
            ["query_model_inventory"] = OperatingMode.InspectOnly,
            ["query_analysis_results"] = OperatingMode.Analysis,
            ["query_design_summary"] = OperatingMode.Analysis,
        };

    private static readonly HashSet<string> CompactWorkflowOnlyTools = new(StringComparer.Ordinal)
    {
        "query_model_inventory",
        "query_analysis_results",
        "query_design_summary"
    };

    private static readonly HashSet<string> CompactWorkflowExposedTools = new(StringComparer.Ordinal)
    {
        // Connection & session lifecycle (8)
        "get_etabs_status",
        "get_session_info",
        "start_etabs",
        "attach_to_etabs",
        "open_model",
        "disconnect",
        "prepare_close_etabs",
        "close_etabs",

        // Model inspection (3: summary + details + typed inventory query)
        "get_model_summary",
        "get_object_details",
        "query_model_inventory",

        // Analysis & design execution (5)
        "validate_model",
        "run_analysis",
        "get_analysis_status",
        "run_design",
        "get_design_status",

        // Consolidated analysis/design results + result handle drilldown (3)
        "query_analysis_results",
        "query_design_summary",
        "get_result_page",

        // Batch-first model creation (3)
        "create_model",
        "create_model_batch",
        "save_model_as",

        // Change-set workflow (3)
        "preview_change_set",
        "apply_change_set",
        "restore_backup",
    };

    private static readonly HashSet<string> OptimizedHiddenTools = new(StringComparer.Ordinal)
    {
        // Redundant or no-op tools
        "cancel_analysis",
        "get_file_info",
        "get_units",

        // Single-item creation tools superseded by create_model_batch
        "add_material",
        "add_frame_section",
        "add_slab_section",
        "add_wall_section",
        "add_stories",
        "add_point",
        "add_frame",
        "add_area",
        "assign_restraint",
        "add_diaphragm",
        "assign_diaphragm",
        "add_load_pattern",
        "add_load_case",
        "add_load_combo",
        "assign_load",
        "set_mass_source",
    };

    public static IReadOnlyDictionary<string, OperatingMode> RegisteredMinimumModes => MinimumModeByTool;

    public static OperatingMode GetMinimumOperatingMode(string toolName) =>
        MinimumModeByTool.TryGetValue(toolName, out var mode)
            ? mode
            : OperatingMode.FullLocalControl;

    public static bool IsToolExposed(string toolName, OperatingMode mode, CatalogProfile profile) => profile switch
    {
        CatalogProfile.LegacyFull => !CompactWorkflowOnlyTools.Contains(toolName),
        CatalogProfile.ModeFiltered => !CompactWorkflowOnlyTools.Contains(toolName) && mode >= GetMinimumOperatingMode(toolName),
        CatalogProfile.Optimized => !CompactWorkflowOnlyTools.Contains(toolName) && mode >= GetMinimumOperatingMode(toolName) && !OptimizedHiddenTools.Contains(toolName),
        CatalogProfile.CompactWorkflow => CompactWorkflowExposedTools.Contains(toolName) && mode >= GetMinimumOperatingMode(toolName),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null)
    };
}
