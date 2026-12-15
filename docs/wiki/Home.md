# ETABS MCP Server Documentation (`docs/wiki`)

This directory contains architecture and safety reference documents for **ETABS MCP Server** (`.NET 10`, Windows x64, local CSI ETABS 22.7 COM interop).

> **Note:** For the main overview, prerequisites, client setup, and known engineering limitations (`NON_EQUIVALENT` internal reconstruction verdict, `UNVERIFIED` live smoke test status), start at the root [README.md](../../README.md).

## Architecture & Safety
- [Architecture Overview](architecture.md)
- [Configuration & Audit Log](configuration-and-audit.md)
- [Change-Set Safety (Preview / Confirm / Apply)](change-set-safety.md)
- [Token-Efficient Result Contracts](token-efficient-result-contracts.md)

## ETABS Integration & Workflows
- [ETABS API Compatibility](etabs-api-compatibility.md)
- [MCP Host Configuration](mcp-host-configuration.md)
- [Analysis Jobs](analysis-jobs.md)
- [Design Jobs](design-jobs.md)
- [GUI Parity Workflows](gui-parity-workflows.md)

## Verification & Packaging
- [Live Disposable Smoke Test Checklist](../LIVE_SMOKE_TEST.md)
- [Release & Packaging](release-and-packaging.md)
- [Clean-Machine Test Procedure](clean-machine-test-procedure.md)
- [Licensed Engineer Sign-Off Template](engineer-sign-off-template.md)
