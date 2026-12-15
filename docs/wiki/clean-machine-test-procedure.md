---
title: Clean-machine packaging test procedure
---

# Clean-Machine Packaging Test Procedure

`release-and-packaging.md` names clean-machine validation as a release gate:
install the complete self-contained package on a separate Windows x64
machine with licensed ETABS 22.x, configure a writable data root, and
complete official stdio-client initialization without relying on a local
.NET runtime. This page is the exact procedure. It has not been executed —
no second machine is available in this authoring session.

## Precondition

Build a fresh self-contained package from the target commit using
`tools\publish-win-x64.ps1` on a development machine with licensed ETABS 22.7
installed, and confirm `tools\artifacts\publish\win-x64\` is up to date.

## Target machine requirements

- Windows x64.
- Licensed ETABS 22.x installed for the account that will run the server.
- **No local .NET 10 runtime or SDK installed** — this is the entire point of
  the test; a self-contained package must not need one. If .NET 10 happens to
  already be present on the chosen machine, either use a machine without it
  or explicitly verify (`where dotnet` returns nothing, or a fresh VM/
  container) that the test isn't accidentally relying on it.
- No prior copy of this repository or its `tools\artifacts\publish\win-x64`
  output already present.

## Procedure

1. On the development machine, after confirming the package is current (see
   Precondition), zip the complete
   `tools\artifacts\publish\win-x64\` directory — every file in it, not just
   the `.exe`.
2. Transfer the zip to the clean target machine by a method that does not
   require .NET (e.g. a file share, USB drive, or cloud-storage download —
   not a `dotnet`-based tool).
3. On the target machine, extract the zip to a writable location, for
   example `C:\ETABS-MCP\`. Do not extract under `C:\Program Files\` unless
   you also complete step 5's data-root configuration, since that location
   is not writable by a standard user.
4. Confirm no local .NET runtime is being used: run
   `Get-Command dotnet -ErrorAction SilentlyContinue` in PowerShell — if it
   resolves to nothing (or resolves to a `dotnet` that is unrelated to this
   package), the test's core claim is testable. If the machine does have a
   .NET runtime installed, note this in the evidence record as a caveat —
   the test still exercises deployment mechanics but cannot fully prove the
   no-local-runtime claim on that machine.
5. If the extraction directory is not writable by the launching user
   (e.g. under `Program Files`), set the `EtabsMcp__DataRoot` environment
   variable to a writable absolute path before launch, per
   `configuration-and-audit.md` and `mcp-host-configuration.md`:
   ```
   setx EtabsMcp__DataRoot "C:\ETABS-MCP-Data"
   ```
   (open a new terminal after `setx` for it to take effect, or set it as a
   process/session environment variable in whatever host launches the
   server).
6. Configure an MCP host on the target machine to launch the published
   executable directly (not through `dotnet`):
   ```json
   {
     "mcpServers": {
       "etabs": {
         "command": "C:\\ETABS-MCP\\EtabsMcp.Server.exe",
         "args": []
       }
     }
   }
   ```
   Use whichever host is available on the clean machine — see
   [MCP host configuration](mcp-host-configuration.md) and the root
   [README.md](../../README.md) for per-host config file locations.
7. Start the host and confirm the server initializes: the host's tool list
   should show the full registered tool set (see
   `mcp-host-configuration.md` and `McpStdioIntegrationTests.cs`'s
   `Official_client_initializes_stdio_server_and_discovers_lifecycle_tools`
   test for the exact expected tool names).
8. Call `get_etabs_status` through the host and confirm a structured,
   successful response.
9. With licensed ETABS 22.x installed on this machine, call `start_etabs`
   and confirm a new ETABS process launches, then `close_etabs` to clean up.
10. Record the audit log location actually used (derived from the
    `EtabsMcp__DataRoot` you configured, or the default beside the
    executable) and confirm `audit.jsonl` was created and contains the
    expected records for the calls above.

## Evidence to archive

- The exact target-machine OS build/version.
- Confirmation of .NET runtime absence (or the caveat noted in step 4).
- Screenshot or transcript of the host's tool list.
- The `get_etabs_status`, `start_etabs`, `close_etabs` responses.
- The archived `audit.jsonl` excerpt.
- Any deviation from the steps above and why.

Save these under `docs/wiki/evidence/clean-machine/<date>/`.

## Status

**Blocked.** No second Windows x64 machine is available in this authoring
session. This procedure is ready to execute once the package is
regenerated post-`dee7a12` per the precondition above.
