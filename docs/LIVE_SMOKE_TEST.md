# Live ETABS Disposable Smoke Test (`v0.1.0-preview`)

- **Current Status on Final Candidate Commit:** **`UNVERIFIED`** (deferred by owner approval gate; not executed automatically).
- **Safety Rule:** Run **only** on a fresh, disposable synthetic model created by the smoke-test script. Never run against an open user ETABS instance or any real project model.

## Prerequisites
- Windows x64 with licensed **CSI ETABS 22.7.0** installed locally
- No conflicting user ETABS windows open (or explicit isolation verified)
- Built `EtabsMcp.Server.exe` from the exact candidate commit

## Checklist (7 Steps)
1. [ ] **Start & Connect:** Launch a disposable ETABS instance via `start_etabs` and verify `get_etabs_status` reports `connected: true` and `ownership: started_by_server`, recording exact ETABS version.
2. [ ] **Create Small Synthetic RC Frame:** Create a blank model (`create_model`), define concrete material (`C30`), column (`C400x400`) & beam (`B300x500`) sections, 1 bay (5 m x 5 m) x 2 stories (3.5 m each), gravity (`DEAD`, `LIVE`) + lateral (`EQX`) loads, and base pinned/fixed restraints via `preview_change_set` -> human approval -> `apply_change_set`.
3. [ ] **Save Disposable Model:** Save under an allowlisted temp folder (`save_model_as` -> `<temp>\smoke_rc_frame.edb`).
4. [ ] **Run Analysis:** Execute `run_analysis` and poll `get_analysis_status` until `succeeded`.
5. [ ] **Read Base Reactions & Story Drifts:** Call `get_base_reactions` and `get_story_drifts`; confirm non-empty, unit-labeled JSON with vertical equilibrium consistent with applied gravity loads.
6. [ ] **Close & Reopen:** Close the disposable instance (`close_etabs`), reopen `<temp>\smoke_rc_frame.edb` via `open_model`, and confirm `get_model_summary` matches the saved story/frame/point counts.
7. [ ] **Record Evidence:** Record exact ETABS version, candidate Git commit SHA, date, and pass/fail result, then delete the temporary disposable folder.

## Helper Script

Use `tools/run-live-smoke-test.ps1` (requires explicit `-ConfirmDisposableRun` switch to run):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\run-live-smoke-test.ps1 -ConfirmDisposableRun
```
