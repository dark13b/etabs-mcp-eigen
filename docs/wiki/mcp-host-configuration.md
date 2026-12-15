# MCP Host Configuration

The server uses the official `ModelContextProtocol` C# SDK 2.2.0 over stdio.
The v2 SDK prefers MCP `2026-07-28` discovery/per-request negotiation and
continues to accept legacy clients that negotiate `2025-11-25` or earlier.
Stdout is reserved for MCP JSON-RPC traffic; host and application logs go to
stderr.

Development configuration:

```json
{
  "mcpServers": {
    "etabs": {
      "command": "dotnet",
      "args": [
        "C:\\path\\to\\etabs-mcp\\src\\EtabsMcp.Server\\bin\\Debug\\net10.0\\EtabsMcp.Server.dll"
      ]
    }
  }
}
```

## Published Windows configuration

Build a self-contained Windows x64 package from the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\publish-win-x64.ps1
```

The script writes a fresh package to the ignored
`tools\artifacts\publish\win-x64\` directory. Deploy the complete directory
to the target machine; do not copy only the executable.

Use the published executable directly rather than `dotnet`:

```json
{
  "mcpServers": {
    "etabs": {
      "command": "C:\\Program Files\\ETABS-MCP\\EtabsMcp.Server.exe",
      "args": []
    }
  }
}
```

The package is self-contained for the .NET runtime, not for ETABS. The host
must be Windows x64 with a licensed ETABS 22.x installation available to the
current user. It does not install ETABS, include a license, or establish a
remote connection, and it does not ship CSI's `ETABSv1.dll` — the server
resolves it at startup from the user's own installation (`ETABS_INSTALL_DIR`
if set, otherwise `C:\Program Files\Computers and Structures\ETABS*`) and
throws a clear error if it cannot be found. Configure a writable absolute
`EtabsMcp__DataRoot` through the MCP host's environment mechanism when the
deployment directory is not writable.

Registered Phase 1 tools:

- `get_etabs_status`
- `start_etabs`
- `attach_to_etabs`
- `disconnect`
- `close_etabs`
- `prepare_close_etabs`
- `get_session_info`

`close_etabs` is marked destructive and currently refuses any ETABS instance
the server did not start. It does not treat attachment as permission to close a
user-owned application.

Integration tests use the SDK's own `StdioClientTransport` and `McpClient` to
launch the process, negotiate the current and legacy supported protocol paths,
list tools, and shut the child process down. They also invoke
`get_session_info` and verify the existing text-envelope schema version,
revision, success, and canonical-unit fields. This is the authoritative
transport smoke test.
