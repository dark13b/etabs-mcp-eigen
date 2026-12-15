# Configuration and Audit Logging

## Configuration

The server reads standard .NET configuration keys under `EtabsMcp`:

| Key | Default |
|---|---|
| `Mode` | `EditWithConfirmation` |
| `DataRoot` | `etabs-mcp-data` beside the server binaries |
| `AllowlistedRoots:0..n` | `<DataRoot>\models` |
| `AuditLogPath` | `<DataRoot>\audit.jsonl` |
| `MaxStructuredResponseBytes` | `1000000` |
| `MaxNativeResultRows` | `10000` |

Environment variables use double underscores, for example
`EtabsMcp__DataRoot`. Allowlisted roots and the audit path must be absolute;
the audit file must use `.jsonl`. Roots are canonicalized and deduplicated with
case-insensitive Windows semantics. Startup fails loudly on invalid values.
`MaxStructuredResponseBytes` must be an integer of at least `1024` and limits
the UTF-8 serialized model-facing business JSON before it is returned to the
MCP host. The minimum accommodates the stable `RESPONSE_TOO_LARGE` error.
The native MCP result metadata is added outside that bounded text payload. Use a
narrower filter or pagination when a response exceeds the limit.

`MaxNativeResultRows` must be a positive integer. It caps the global
pier-force and spandrel-force row count accepted by both the ETABS adapter and
the application service before managed result-row mapping, filtering, or page
construction. A larger result fails with `RESPONSE_TOO_LARGE`; callers must
reduce the selected cases/combinations or use a smaller model/result set.
This is deliberately separate from `MaxStructuredResponseBytes`: it limits
upstream row materialization, whereas the latter limits the returned model-facing
business JSON. ETABS supplies these two APIs as native global result arrays, so this
boundary cannot prevent the native API from allocating those arrays before it
returns to the adapter.

## Published Windows deployment

The self-contained `win-x64` package starts with its data root beside the
published executable. Deployers should set the absolute
`EtabsMcp__DataRoot` environment variable to a writable local directory when
the package is installed under a protected location such as `Program Files`.
The derived model root and audit-log path remain under that data root unless
they are explicitly configured. See [MCP host configuration](mcp-host-configuration.md)
for the package command and host entry.

## Path safety

Model open, Save-As, backup, and restore share one allowlist boundary. It accepts
only absolute regular filesystem paths under a configured root and rejects DOS
device names or namespace forms and paths containing an existing reparse point
(including a junction that is lexically in-root but resolves elsewhere).

ETABS ultimately consumes these paths as strings, so validation and the later
open/save call cannot share a no-follow operating-system handle. Deploy only on
a trusted local filesystem where another principal cannot replace a validated
path with a reparse point between validation and ETABS use.

## Audit records

Every lifecycle tool outcome appends one JSON object per line with:

- UTC timestamp
- session ID
- operation name
- success flag or stable error code
- duration in milliseconds
- model revision

Records contain no tool arguments, model text, credentials, or machine-locking
license identifiers. Writes are serialized so concurrent calls cannot merge or
corrupt lines.

Tests cover configuration validation, ten concurrent audit writes, JSON parsing,
and a real MCP `get_session_info` call producing exactly one audit record in an
isolated temporary data root.

## Enforced lifecycle permissions

| Operation | Minimum mode |
|---|---|
| Status, session info, attach, disconnect | `InspectOnly` |
| Start ETABS, close a server-started instance | `Analysis` |
| Read ETABS analysis results | `Analysis` |
| Request closure of an attached instance | `FullLocalControl` |

The current `close_etabs` tool still refuses attached instances even in
`FullLocalControl`; that operation additionally requires the stronger
confirmation-token workflow. Permission checks run before gateway access.

The stdio integration test launches in `InspectOnly`, calls `start_etabs`,
asserts `MODE_FORBIDS_OPERATION`, verifies the ETABS process count did not
change, and verifies the refusal audit record.

An unconfirmed close is allowed only for a server-started instance in
`Connected` state with no model path. Any open model returns
`CONFIRMATION_REQUIRED`; attached instances remain refused.
