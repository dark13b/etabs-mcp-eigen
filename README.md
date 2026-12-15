# ETABS MCP — Eigen (`v0.1.0-preview`)

> **Developer Preview — Source-Only Release**
>
> This is an independent, free, open-source [Model Context Protocol (MCP)](https://modelcontextprotocol.io) server for local Windows workstations running **[CSI ETABS](https://www.csiamerica.com/products/etabs)**. It is **not** affiliated with, endorsed by, or supported by Computers and Structures, Inc. (CSI). `ETABS` is a registered trademark of CSI. Users must supply their own validly licensed local ETABS installation.
>
> **Engineering Disclaimer:** This software performs no independent structural engineering judgment and provides no warranty. Every output must be independently verified by a qualified, licensed structural engineer (Engineer of Record) before any design or construction decision.
>
> **Live Smoke Test Status (Final Candidate Commit):** `UNVERIFIED` — see [docs/LIVE_SMOKE_TEST.md](docs/LIVE_SMOKE_TEST.md).

---

## What It Is & Who It's For

**ETABS MCP Server** is a local `.NET 10` stdio MCP server that lets MCP-compatible AI assistants (Claude Desktop, Claude Code, Codex, VS Code, Cursor) inspect, analyze, and — only with explicit permission and human confirmation — edit a locally open CSI ETABS model via ETABS's in-process COM OAPI (`ETABSv1.dll`) isolated on a dedicated STA thread.

It is intended for:
- **Structural engineers** exploring AI-assisted model inspection, QA checks, and controlled automation on disposable or review-gated models.
- **Open-source developers and researchers** building or testing engineering MCP workflows on Windows.

---

## Prerequisites

- **OS:** Windows 10 / 11 x64
- **SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned to `10.0.402` in [global.json](global.json))
- **CSI ETABS:** A validly licensed, locally installed **ETABS 22.7.0** (this is the **only** version tested so far; other 22.x point releases and ETABS 23.x are untested)

This repository does **not** bundle `ETABSv1.dll`, `CSiAPIv1.dll`, CSI manuals, or any ETABS license.

---

## Build From Source

### 1. ETABS-Free Build & Tests (No ETABS License Required)

Core domain, application, safety, pagination, and audit tests build and run on any machine without ETABS installed:

```powershell
dotnet restore tests/EtabsMcp.Tests/EtabsMcp.Tests.csproj
dotnet build tests/EtabsMcp.Tests/EtabsMcp.Tests.csproj --configuration Release --no-restore
dotnet test tests/EtabsMcp.Tests/EtabsMcp.Tests.csproj --configuration Release --no-build --filter "Category!=RequiresEtabs"
```

### 2. Full Solution Build (Requires Local Licensed ETABS 22.7)

`Directory.Build.props` resolves `ETABSv1.dll` from `$(ETABS_INSTALL_DIR)` (defaulting to `C:\Program Files\Computers and Structures\ETABS 22`):

```powershell
# Set if ETABS is installed in a custom directory:
# $env:ETABS_INSTALL_DIR = "D:\Programs\Computers and Structures\ETABS 22"

dotnet restore EtabsMcp.sln
dotnet build EtabsMcp.sln --configuration Release --no-restore
dotnet test EtabsMcp.sln --configuration Release --no-build --filter "Category!=RequiresEtabs"
```

To publish a self-contained `win-x64` binary (without bundling `ETABSv1.dll`):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\publish-win-x64.ps1
```

---

## MCP Client Setup

Start safely in `InspectOnly` mode (the default) and point `EtabsMcp__AllowlistedRoots__0` at a folder containing disposable test models.

### Claude Desktop (`%APPDATA%\Claude\claude_desktop_config.json`)

```json
{
  "mcpServers": {
    "etabs": {
      "command": "C:\\path\\to\\EtabsMcp.Server.exe",
      "args": [],
      "env": {
        "EtabsMcp__Mode": "InspectOnly",
        "EtabsMcp__DataRoot": "C:\\ETABS-MCP-Data",
        "EtabsMcp__AllowlistedRoots__0": "C:\\ETABS-Models"
      }
    }
  }
}
```

### Claude Code (`.mcp.json` in project root)

```json
{
  "mcpServers": {
    "etabs": {
      "type": "stdio",
      "command": "C:\\path\\to\\EtabsMcp.Server.exe",
      "args": [],
      "env": {
        "EtabsMcp__Mode": "InspectOnly",
        "EtabsMcp__DataRoot": "C:\\ETABS-MCP-Data",
        "EtabsMcp__AllowlistedRoots__0": "C:\\ETABS-Models"
      }
    }
  }
}
```

### OpenAI Codex CLI (`~/.codex/config.toml`)

```toml
[mcp_servers.etabs]
command = "C:\\path\\to\\EtabsMcp.Server.exe"
args = []

[mcp_servers.etabs.env]
EtabsMcp__Mode = "InspectOnly"
EtabsMcp__DataRoot = "C:\\ETABS-MCP-Data"
EtabsMcp__AllowlistedRoots__0 = "C:\\ETABS-Models"
```

### VS Code (`.vscode/mcp.json`)

```json
{
  "servers": {
    "etabs": {
      "type": "stdio",
      "command": "C:\\path\\to\\EtabsMcp.Server.exe",
      "args": [],
      "env": {
        "EtabsMcp__Mode": "InspectOnly",
        "EtabsMcp__DataRoot": "C:\\ETABS-MCP-Data",
        "EtabsMcp__AllowlistedRoots__0": "C:\\ETABS-Models"
      }
    }
  }
}
```

### Cursor (`.cursor/mcp.json`)

```json
{
  "mcpServers": {
    "etabs": {
      "command": "C:\\path\\to\\EtabsMcp.Server.exe",
      "args": [],
      "env": {
        "EtabsMcp__Mode": "InspectOnly",
        "EtabsMcp__DataRoot": "C:\\ETABS-MCP-Data",
        "EtabsMcp__AllowlistedRoots__0": "C:\\ETABS-Models"
      }
    }
  }
}
```

---

## First Read-Only Example

1. Open **one** ETABS 22.7.0 window with a disposable sample model loaded.
2. Start your MCP host in default `InspectOnly` mode.
3. Ask your assistant:
   - *"Call `attach_to_etabs`, then `get_model_summary`, `list_stories`, and `list_materials`."*
4. The server attaches to the single local ETABS process (refusing if multiple instances are open unless an explicit PID is given) and returns unit-labeled JSON without modifying the model.

---

## Permission Modes & Safety Controls

The server defaults to **`InspectOnly`** (`Program.cs`) and enforces four progressive modes:

| Mode | Allowed Operations |
| --- | --- |
| `InspectOnly` *(default)* | Attach/disconnect, read model metadata, geometry, sections, materials, definitions, load assignments, `validate_model`, and job status queries. No analysis execution, no edits, no saves. |
| `Analysis` | Adds `start_etabs`, `open_model` on **server-owned** instances (allowlisted roots only), `prepare_close_etabs`/`close_etabs` on **server-owned** instances, running analysis/design jobs, and reading analysis/design results. |
| `EditWithConfirmation` | Adds `open_model` on attached instances, model creation, editing, `save_model_as`, `preview_change_set`, `apply_change_set`, and `restore_backup` — all gated by `PathAllowlist`, single-use payload-bound confirmation tokens, `LocalFileHumanApprovalGate`, and backup-before-mutation. |
| `FullLocalControl` | Adds closing **attached** user-owned ETABS instances (confirmation-gated) and full local control (still subject to allowlisting, confirmation tokens, and audit logging). |

---

## Privacy (100% Local-Only)

- **Transport:** Local `stdio` JSON-RPC only. No listening network sockets.
- **Zero outbound telemetry or network calls:** No `HttpClient`, `Socket`, or remote analytics exist in `src/`.
- **Local audit log:** Lifecycle and mutating calls append non-sensitive JSONL entries to `<DataRoot>\audit.jsonl`. Local paths, tokens, and raw prompts are redacted by `SafeErrorMessages` and `TelemetryContext`.

---

## Known Limitations (Read Before Use)

1. **Live Smoke Test (`v0.1.0-preview` candidate commit): `UNVERIFIED`.** No live ETABS smoke test has been executed on the final candidate commit yet. A disposable smoke-test script and checklist are provided in [docs/LIVE_SMOKE_TEST.md](docs/LIVE_SMOKE_TEST.md).
2. **Engineering Equivalence Verdict: `NON_EQUIVALENT`.** In internal Phase VI reconstruction testing (`P6-R0`) against a single reference reinforced-concrete building, the strict validator recorded **`NON_EQUIVALENT`** with **12 safety-critical disqualifiers**:
   - Concrete beam design row matching coverage was **~39%** (**3,577 of 9,205** rows matched; `0` numerical failures on matched rows, with remaining rows unresolved primarily due to split-station cut-side ambiguity in ETABS's `GetSummaryResultsBeam` OAPI).
   - **Joint-displacement, frame-force, and story-drift rows had missing entries** in the tested reconstruction (including omitted orphan/unconnected points and minor auto-mesh slivers).
3. **Supervised Testing Only — Unseen Models Unverified.** Real-world reconstruction testing was **supervised (non-blind)** under a single non-elevated Windows user account. Generalization to unseen buildings, steel braced frames, irregular topologies, or other design codes is **unverified**.
4. **Performance Figures Are Internal Only.** Any Phase VI latency or token-efficiency comparisons are internal workload measurements (before vs. after server optimizations), not benchmarks against external tools and not external LLM provider billing measurements.
5. **Native ETABS 22.7 OAPI Gaps.** Features missing from ETABS 22.7's `ETABSv1.dll` — including `FrameObj.GetLocalAxesAdvanced`/`SetLocalAxesAdvanced`, shear wall `StartDesign`/`GetCode`/`SetCode`, ACI 318-19 Preference Item 9, and Overwrite Item 13 reset — truthfully return `NATIVE_OAPI_UNSUPPORTED`.
6. **Single-Version & Single-Elevation Constraint.** Tested only on **ETABS 22.7.0**. The MCP host and ETABS must run at the same Windows elevation level (both non-elevated is recommended) so COM Running Object Table (ROT) attachment succeeds.

---

## Tool Catalog (85 Registered Tools)

Generated directly from `src/EtabsMcp.Server/Tools/*.cs`. Note that `EtabsMcp__CatalogProfile` (`CompactWorkflow`, `Optimized`, `ModeFiltered`, `LegacyFull`) and `EtabsMcp__Mode` filter which tools are exposed to the client at runtime.

- **ConnectionTools (8):** `get_etabs_status`, `start_etabs`, `attach_to_etabs`, `open_model`, `disconnect`, `prepare_close_etabs`, `close_etabs`, `get_session_info`
- **ModelReadTools (27):** `get_model_summary`, `get_file_info`, `get_units`, `list_stories`, `list_points`, `list_restraints`, `list_frames`, `list_frame_sections`, `list_load_patterns`, `list_auto_lateral_definitions`, `list_materials`, `list_load_cases`, `list_load_combos`, `list_groups`, `list_diaphragms`, `list_pier_labels`, `list_spandrel_labels`, `list_grid_systems`, `list_areas`, `list_links`, `list_slab_sections`, `list_wall_sections`, `list_link_properties`, `get_mass_source`, `get_design_preferences`, `get_object_details`, `list_load_assignments`
- **ModelEditingTools (24):** `create_model`, `create_model_batch`, `add_material`, `add_frame_section`, `add_slab_section`, `add_wall_section`, `add_point`, `add_frame`, `add_area`, `add_diaphragm`, `add_pier_label`, `add_spandrel_label`, `assign_diaphragm`, `assign_pier_label`, `assign_spandrel_label`, `assign_restraint`, `add_load_pattern`, `add_grid_system`, `add_stories`, `add_load_case`, `add_load_combo`, `set_mass_source`, `assign_load`, `save_model_as`
- **AnalysisTools (6):** `validate_model`, `run_analysis`, `run_design`, `get_analysis_status`, `get_design_status`, `cancel_analysis`
- **AnalysisResultTools (10):** `get_base_reactions`, `get_joint_displacements`, `get_joint_reactions`, `get_frame_forces`, `get_area_forces`, `get_shell_stresses`, `get_pier_forces`, `get_spandrel_forces`, `get_story_drifts`, `get_modal_participation`
- **DesignResultTools (3):** `get_steel_design_summary`, `get_concrete_beam_design_summary`, `get_concrete_column_design_summary`
- **ChangeSetTools (3):** `preview_change_set`, `apply_change_set`, `restore_backup`
- **CompactWorkflowTools (3):** `query_model_inventory`, `query_analysis_results`, `query_design_summary`
- **ResultHandleTools (1):** `get_result_page`

---

## Contributing, Security & License

- **Contributing:** See [CONTRIBUTING.md](CONTRIBUTING.md) (including how to contribute without an ETABS license) and [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).
- **Security:** See [SECURITY.md](SECURITY.md) for private vulnerability reporting.
- **License:** [MIT License](LICENSE) — see [NOTICE](NOTICE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- **Maintainer:** Hasan Zayni.
