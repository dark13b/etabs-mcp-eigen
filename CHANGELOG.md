# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.1.0-preview] — Unreleased (Developer Preview)

### Highlights
- First open-source, source-only Developer Preview under the **MIT License**.
- **.NET 10** (`net10.0`) Windows x64 stdio MCP server bridging local MCP clients to a licensed CSI ETABS 22.x installation via STA COM (`ETABSv1.dll` resolved at runtime from `ETABS_INSTALL_DIR`).
- **85 registered MCP tools** across 9 tool groups (connection/lifecycle, read-only inspection, model editing, analysis jobs, analysis results, design summaries, change sets, compact workflows, and result-handle pagination).
- **Safety-first defaults:** `InspectOnly` default read-only mode, explicit `EditWithConfirmation` / `FullLocalControl` gates, single-use payload-bound confirmation tokens, local human approval gate, path allowlisting, multi-instance COM refusal, and sanitized local `audit.jsonl`.
- **ETABS-free contributor test suite:** `EtabsMcp.Tests` builds and runs **274** Domain and Application tests on machines without CSI ETABS installed.

### Known Limitations
- Verified against **ETABS 22.7.0** only; other 22.x and 23.x builds are untested.
- Live smoke test on the final `v0.1.0-preview` candidate commit is **UNVERIFIED** (disposable script and checklist provided in `docs/LIVE_SMOKE_TEST.md`).
- Internal supervised reconstruction evaluation (`P6-R0`) remains `NON_EQUIVALENT` (12 safety-critical disqualifiers, ~39% beam design row match coverage, and missing joint-displacement/frame-force/story-drift rows); generalization to unseen models is unverified.
