# Security Policy

## Scope & Threat Model

ETABS MCP Server is a **local-only stdio MCP server** for a single Windows workstation running CSI ETABS. It is not designed for remote/network exposure or multi-tenant hosting.

Core security boundaries:
- **Default read-only mode (`InspectOnly`):** Mutations, saves, and analysis execution are blocked unless explicitly enabled.
- **Explicit mutation confirmation:** Editing and Save-As require `EditWithConfirmation` or `FullLocalControl`, single-use payload-bound confirmation tokens, `LocalFileHumanApprovalGate`, and backup-before-mutation.
- **Path allowlisting:** `PathAllowlist` restricts file operations to configured absolute roots and rejects symlinks/reparse points and DOS device names.
- **No outbound network or telemetry:** Zero network clients exist in `src/`.
- **Sanitized local audit log:** `SafeErrorMessages` and `TelemetryContext` redact local Windows/UNC paths, tokens, and sensitive strings before writing to `audit.jsonl`.

## Supported Versions

| Version | Supported |
| --- | --- |
| `0.1.0-preview` (`main`) | Yes |

## Reporting a Vulnerability

**Do not open a public GitHub issue for security vulnerabilities.**

Report vulnerabilities privately using **GitHub Security Advisories** ("Report a vulnerability" in the repository's Security tab). Please include:
- Affected component and reproduction steps using synthetic data only (never attach real `.EDB` files).
- Expected impact (e.g., mode bypass, allowlist bypass, confirmation bypass, secret/path leakage).

We aim to acknowledge reports within 5 business days and triage within 10 business days.
