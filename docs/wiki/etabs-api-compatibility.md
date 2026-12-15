# ETABS API Compatibility

## Gate

Target: CSI ETABS 22.7 on Windows, x64, using the `ETABSv1.dll` shipped with
the local installation.

Phase 0 must verify the install, DLL, CHM documentation, .NET 8 interop,
attachment behavior, COM threading/apartment requirements, modal-dialog
behavior, and the exact API signatures needed by Phases 1–3.

## Compatibility matrix

| Check | Evidence | Status |
|---|---|---|
| ETABS 22.7 installed | `ETABS.exe` file/product version `22.7.0.4095` at `C:\Program Files\Computers and Structures\ETABS 22\ETABS.exe` | Verified 2026-07-11 |
| `ETABSv1.dll` path/version/bitness | File/product version `2.10.0.0`; assembly identity `ETABSv1, Version=1.0.0.0`; loaded by an x64 process from the ETABS 22 install | Verified 2026-07-11 |
| Local API help | `CSI API ETABS v1.chm` found beside ETABS | Verified 2026-07-11 |
| .NET 8 x64 load and API round-trip | .NET runtime `8.0.22`; start, version read, initialize, `NewBlank`, save, and exit all returned `0`; generated model excluded under `tools/artifacts/phase0/` | Verified 2026-07-11 |
| Attach to running instance | Same-user/same-integrity read-only `GetObject` probe succeeded; cross-user/elevated attachment is unsupported and the server will report guidance rather than retry across boundaries | Verified with constraint 2026-07-11 |
| Threading/apartment behavior | Dedicated MTA and STA threads independently attached and read the same model with return code `0`; product calls will still be serialized because ETABS state is shared | Verified 2026-07-11 |
| Modal-dialog behavior | With the user-confirmed license dialog open, `GetVersion` and `Story.GetStories` both returned `0`; two stories were read in 1.084 s. Other modal classes remain timeout-guarded | Verified for license dialog 2026-07-11 |
| Transaction/rollback API | Reflection scan found no transaction, rollback, undo, revert, or backup API members; backup + Save-As remains mandatory | Verified absent 2026-07-11 |
| Area section classification | `PropArea.GetNameList(..., 0)` returns slab and wall names, but `GetTypeOAPI` returned orientation `Wall` for both ETABS 22 probe properties; classify each entry with `GetSlab` then `GetWall` | Verified live 2026-07-13 |
| Shell labels and area assignments | `Diaphragm.SetDiaphragm(name, semiRigid)`, `PierLabel.SetPier(name)`, `SpandrelLabel.SetSpandrel(name, isMultiStory)`, plus `AreaObj.SetDiaphragm/SetPier/SetSpandrel`; slab retained diaphragm, while wall retained pier/spandrel labels | Verified live 2026-07-13 |
| Phase 1–5 function inventory | Exact shipped-assembly members are recorded on the indexed inventory page; CHM semantics remain a per-feature implementation gate | Verified for go/no-go 2026-07-11 |

Do not treat API members outside the plan's verified-facts section as
confirmed until they are checked against the local ETABS 22.7 CHM.

## Spike 1 findings

The v22 concrete `Helper` class implements `CreateObjectProgID` explicitly;
the helper must be referenced through the `cHelper` interface. A successful
new-model sequence is `ApplicationStart` -> `InitializeNewModel` ->
`File.NewBlank` -> `File.Save` -> `ApplicationExit`. Calling `File.Save`
without `File.NewBlank` returned `1`, which the spike reports as a failure.

## Spike 2 findings

A read-only `GetObject("CSI.ETABS.API.ETABSObject")` call succeeded and returned
ETABS 22.7.0. The attached model filename was
`C:\path\to\etabs-mcp\Test.$et` and it was unlocked. Another visible ETABS
window showed a different user model, so callers must report and require the
attached model identity rather than infer it from the foreground window. The
probe did not save, unlock, close, or otherwise mutate the attached session.

## Spike 3 findings

Fresh dedicated MTA and STA threads each created their own helper, attached,
called `GetVersion`, and read the same model path successfully. Both calls
returned `0`. This establishes that either apartment can perform the tested
read operation; it does not establish concurrent-call safety. The product
architecture therefore retains one serialized gateway thread and a FIFO queue.

## Modal/watchdog probe

The spike has a `--watchdog` mode that bounds a read-only API call at ten
seconds and exits loudly on timeout. A baseline call without a modal dialog
must pass. The blocking behavior with a deliberately opened ETABS modal dialog
remains a manual test because the server must never auto-dismiss or synthesize
answers to ETABS dialogs.

The controlled About-dialog probe showed that a benign modal does not block
all API reads: `GetVersion` returned code `0` in under one second. During UI
cleanup the automation surface reported a separate standalone-license overlay
and then captured the wrong window, so input was stopped to protect the user's
other ETABS session. The About dialog may require manual OK/Escape dismissal
on the disposable `Test` instance. No license or recovery prompt was answered.

A second watchdog call also returned `0` while the UI automation layer reported
a `365 days left on Standalone License` overlay. Because the same UI layer had
already captured the wrong window, this is suggestive only and is not accepted
as proof that the license overlay belonged to the API-attached instance.

The user then explicitly confirmed that the ETABS license dialog was open.
Under that confirmed state, the bounded probe returned `0` from both
`GetVersion` and `Story.GetStories`, read two stories, and completed in 1.084
seconds. This installation therefore permits those reads while that license
dialog is open. Recovery, upgrade, and file prompts remain distinct dialog
classes and are handled by the same timeout-and-guidance policy rather than
being auto-dismissed.

The user also supplied a screenshot confirming the tested dialog identity:
ETABS feature `EtabUL`, version 22, standalone license, displayed over the
About ETABS window. The screenshot showed 365 days remaining at capture time.
Machine-locking identifiers visible in the dialog are intentionally not copied
into repository documentation.

## Phase 0 decision

**GO: .NET 8 x64 with the locally installed ETABS 22.7 API assembly.** The
supported attach boundary is the same Windows user and integrity level. The
gateway will serialize all ETABS calls, enforce timeouts, report attached model
identity, and never answer or dismiss application dialogs. No .NET Framework
fallback is required by the collected evidence.
