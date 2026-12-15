---
title: Licensed structural-engineer sign-off template
---

# Licensed Structural-Engineer Sign-Off Template

Per the engineering plan (§32, risk R17) and `release-checklist.md`'s final
gate, this server's design and analysis outputs are decision-support only
and require review by a licensed structural engineer before any professional
reliance. This is not that review. It is the blank template the review must
be recorded in. No entry below has been completed — there is no engineer,
model run, or tolerance result available in this authoring session to record.

## Scope of this sign-off

This sign-off covers exactly the items listed below, for the exact commit
hash and evidence files cited. It does not certify the software generally,
does not extend to future changes, and does not constitute engineering
approval of any specific project model a user later analyzes with this
server. Every design-summary tool response also carries its own permanent
`requires_engineer_review: true` field independent of this document.

## Sign-off record

```
Commit reviewed:            _______________________ (git rev-parse HEAD)
Review date:                _______________________
Reviewer name:               _______________________
License number / jurisdiction: _______________________
```

### 1. Golden-model tolerances (G1-G5)

| Model | Reference doc | Tolerance proposed by developer | Reviewer accepts? (Y/N) | Reviewer comment |
|---|---|---|---|---|
| G1 - cantilever column | `golden-models.md` | Shear/moment 0.1%, displacement 1% | | |
| G2 - simply supported beam | `golden-models.md` | Reaction/moment 0.1%, deflection 1% | | |
| G3 - stacked cantilever | `golden-models.md` | Reaction/moment 0.1%, roof displacement 1% | | |
| G4 - design parity | `gui-parity-workflows.md` | Exact match expected (same engine, API read vs. GUI read) | | |
| G5 - cantilever shear wall | `g5-shell-evidence.md` | Reactions 0.1%; displacement **no tolerance pre-approved** — a mandatory 4x6/8x12/16x24 mesh convergence study must satisfy a 1% medium-vs-fine convergence criterion first, and this reviewer must set the accepted tolerance against the converged result, not the other way around | | |

**Reviewer note required specifically on G5's displacement tolerance:** this
row cannot be marked "accepts" until the three-density convergence study in
`g5-shell-evidence.md` is complete and its medium/fine results satisfy the
1% convergence criterion documented there. Once converged, state whether the
gap between the converged FE displacement and the 0.1485 mm Timoshenko
reference is acceptable given the wall's shear-flexible in-plane stiffness
and the small absolute displacement magnitude, and set the actual accepted
tolerance (which may be tighter or looser than any previously-discussed
figure, and may be absolute rather than relative) — do not treat any
previously-discussed figure as a default to fall back on.

### 2. Design-summary tools

| Tool | Confirms `requires_engineer_review: true` present on every row? | Confirms this is read-only, not design approval? | Reviewer initials |
|---|---|---|---|
| `get_steel_design_summary` | | | |
| `get_concrete_beam_design_summary` | | | |
| `get_concrete_column_design_summary` | | | |

### 3. GUI parity results

Reference: `gui-parity-workflows.md`'s filled comparison template (attach or
link the completed version, not this blank one).

```
Any mismatch found?  Y / N
If Y, list each mismatched field and whether it was remediated before this
sign-off:
_______________________________________________________________
```

### 4. Decision-support limits acknowledged

- [ ] Reviewer confirms this server performs no automatic design approval,
      overwrite, or code-compliance certification.
- [ ] Reviewer confirms every mutation path (change-set apply, Save-As)
      requires explicit confirmation and produces a backup, per
      `change-set-safety.md`.
- [ ] Reviewer confirms the compatibility boundary (licensed local Windows
      x64 ETABS 22.x only, no ETABS 23 claim) is understood and accepted.

### 5. Overall sign-off statement

```
I, ____________________ (licensed structural engineer), have reviewed the
items above for commit ____________ and confirm the stated tolerances and
review-required labeling are appropriate for this software's use as a
decision-support tool. This sign-off does not certify any specific project
model analyzed with this software, nor any future commit beyond the one
reviewed above.

Signature: _______________________   Date: _______________________
```

## Status

**Blocked.** No licensed structural engineer, golden-model results, or
GUI-parity results are available in this authoring session to complete this
template. Do not fill this template with placeholder or assumed values —
leave rows blank until real review occurs.
