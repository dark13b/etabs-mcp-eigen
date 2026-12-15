# Analysis Jobs

Phase 3 begins with four MCP tools:

- `validate_model` returns lock state plus available and selected cases.
- `run_analysis` submits one solver job and immediately returns `job_id`.
- `get_analysis_status` reports `running`, `succeeded`, or `failed` with timestamps and error text.
- `cancel_analysis` reports that ETABS 22 has no stop-analysis API. It never claims cancellation occurred.

Only one analysis job may run at a time. Session state becomes `analyzing` on
submission. Successful completion returns it to `model_open` and marks results
fresh; failure returns it to `model_open` with stale results.

## Live acceptance

The official MCP client validated the disposable Phase 0 model, submitted an
analysis, confirmed honest non-cancellation, polled to `succeeded`, verified
`results_fresh: true`, disconnected, and confirmed the ETABS process remained
open. The JSONL audit is checked from attach/open through every status poll and
disconnect. ETABS integration tests are serialized because the registered COM
instance cannot safely serve parallel clients.

## Initial result tools

- `get_base_reactions` returns canonical `kN` forces, `kN-m` moments, and metre reaction-centroid coordinates.
- `get_joint_displacements` returns metre translations and radian rotations.
- `get_joint_reactions` returns canonical joint forces and moments.
- `get_frame_forces` returns canonical station forces and moments.
- `get_area_forces` returns canonical shell membrane, bending, and transverse forces for one area.
- `get_shell_stresses` returns canonical top, bottom, and average shell stresses for one area.
- `get_pier_forces` and `get_spandrel_forces` return canonical global-table rows after exact label filtering.
- `get_story_drifts` returns drift ratios plus controlling-point coordinates.
- `get_modal_participation` returns periods and cumulative translational/rotational mass ratios.

Both require explicit case/combination arrays; output selection and result reading
occur atomically on the STA queue. Reads fail with `RESULTS_STALE` until a successful
analysis marks the current model revision fresh. ETABS result return code 1 maps to
`NO_RESULTS`, distinguishing an inapplicable case/object from an API outage.

Pier and spandrel APIs are global-table calls: ETABS returns their native rows
before the adapter can apply an exact-label filter or page them. The server
therefore rejects a result count above the configured `MaxNativeResultRows`
limit (default `10,000`) with `RESPONSE_TOO_LARGE` before it maps managed rows.
That protects managed record/filter/page work, but is not a hard bound on the
native ETABS arrays already returned by the COM API. The structured-response
limit remains an independent final-envelope boundary.

The unconstrained Phase 0 fixture successfully exercises analysis, selection,
stale/fresh enforcement, and `NO_RESULTS`. Non-empty numerical golden evidence is
validated numerically on constrained G1; the Phase 0 model remains useful for
`NO_RESULTS` behavior because it has no supports or point objects.

ETABS 22's typed `cAnalysisResults` interface has no story-force method. Story
forces therefore remain assigned to the measured Database Tables investigation;
they are not approximated from unrelated APIs.

The isolated Phase 6 shell fixture now provides live smoke evidence for the
four shell, pier, and spandrel result tools after a static `SHELL_DEAD` solve.
It checks successful structured output, nonempty finite rows, and canonical
units only. G5 remains the separate independent numerical-reference and
tolerance-acceptance gate.
