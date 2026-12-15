# Change-Set Safety

Existing saved models are modified only through `preview_change_set` and
`apply_change_set`. The first supported operation is
`modify_frame_section_assignment`, `modify_restraint`, and
`modify_frame_releases`, `modify_frame_end_offsets`, and `modify_load_case`
(linear-static `Load` entries only), plus `modify_load_combo` (linear-static
`LoadCase` terms only), and frame-only `delete_object`. Destructive deletion
is explicitly warned in the preview. Frame-only `rename_object` rejects name
conflicts before mutation.

Preview requires the exact current `expected_model_revision`, an unlocked model,
unique operation IDs, and existing frame/section references. It returns a random
single-use confirmation token that expires after ten minutes and is bound to the
change-set ID, model revision, server-session model instance, and the exact
validated operation payload. Re-previewing a caller-selected change-set ID does
not let an earlier token authorize the newer payload. Opening or reopening a
model creates a new session model instance, so a preview cannot be applied to a
different model that happens to have the same revision string.

Locked models return `MODEL_LOCKED`; expired tokens return
`CONFIRMATION_EXPIRED`; reused or mismatched tokens return
`CONFIRMATION_REQUIRED`. A change set is capped at 1,000 operations, and
concurrent consumers cannot execute the same token twice.

Apply saves the current model, copies a timestamped `.backup-*.edb` beside it,
then performs operations in order. Each ETABS return code is checked and each
section assignment is read back. The engine stops on first failure and reports
`PARTIAL_MUTATION` with the applied operation IDs and backup path. It never claims
an ETABS transaction or silent rollback.

Successful apply saves to `{model}_rN.edb`, advances the session path/revision,
and invalidates analysis results. `restore_backup` only accepts an existing,
allowlisted `.backup-*.edb` file and reopens it as a new revision.

`save_model_as` is only for a model created during the current server session
and requires a new allowlisted `.edb` destination. It refuses an existing
destination before calling ETABS; changing an existing model must use the
protected change-set workflow.

The live MCP G1 acceptance test exercises preview, confirmation, backup, apply,
read-back, Save-As, stale-state handling, analysis, and numerical verification.
