---
title: GUI parity workflows (steel, concrete beam, concrete column)
---

# Live GUI/Member Parity Workflows

Phase 7's acceptance criterion is that a design summary returned by this
server's read-only tools matches an ETABS-GUI-run design, member by member,
for the same model and load combinations. `design-jobs.md` documents the
verified adapter signatures and the permanent `requires_engineer_review`
labeling; it explicitly does not establish this parity. This page is the
exact, executable procedure for producing that evidence for all three
covered member types (steel, concrete beam, concrete column) from one shared
fixture model, plus the recording template. None of it has been executed in
this authoring session — no ETABS is available here.

## Shared fixture: G4

One model, `G4-design-parity.EDB`, used by all three workflows below so a
single build effort covers all three gates (this is the "G4" referenced in
`golden-models.md`'s design-parity section).

> **2026-07-17 correction notice (first pass):** the original version of this
> section used hedged, non-reproducible language ("e.g.", "or nearest
> ETABS-catalog equivalent," "whatever design code is active"). Every
> parameter below is now a single exact, deterministic value.
>
> **2026-07-17 correction notice (second pass, same day):** the first pass
> still had three gaps, now fixed below: (1) it claimed two independent
> builders would produce "byte-for-byte-equivalent design input" — an
> overclaim, since ETABS model files are not a byte-comparable text format
> and this page cannot guarantee bitwise identity. The intended, achievable
> claim is that two independent builders produce **semantically and
> numerically equivalent design input** — the same numeric properties,
> geometry, loads, and settings, verifiable field by field, not a byte
> comparison. (2) The concrete design definition was missing rebar
> material, cover, bar-arrangement/tie data, Design-vs-Check mode, and
> section design parameters (K-factors/unbraced length) — all now added.
> (3) The steel material relied on ETABS's built-in `A992Fy50` library
> entry without full property verification, and the six load combinations
> were described as "the ASCE 7 basic LRFD set," which overclaims
> completeness/code-certification for a fixture using a generic "Other"
> lateral load pattern rather than a code-classified Wind or Seismic
> pattern — both corrected below.

### Unit system

kN-m-C throughout — set the ETABS model's own working units to kN-m-C
directly at model creation (matching G1-G3's convention), rather than
building in a different unit system and relying on this repository's
canonical-unit conversion layer. G4's purpose is design-value parity, not a
unit-conversion test; see `units-and-quantities.md` for the conversion layer
itself, which is exercised elsewhere.

### Design code editions (exact)

- Concrete: **ACI 318-19**. Set explicitly via Design > Concrete Frame
  Design > View/Revise Preferences > Design Code = `ACI 318-19`. Do not
  leave this at whatever ETABS's installation default happens to be — set
  it, then confirm it via `get_design_preferences` before running design.
- Steel: **AISC 360-16**. Set explicitly via Design > Steel Frame Design >
  View/Revise Preferences > Design Code = `AISC 360-16`. Same confirmation
  requirement as above.

### Geometry (exact coordinates, meters)

One story, two 6 m bays, 3.5 m story height, single frame line at Y = 0 (a
planar frame, consistent with G1-G3's simplification):

| Point | Coordinates (X, Y, Z) |
|---|---|
| `G4_P_A_BASE` | (0, 0, 0) |
| `G4_P_A_ROOF` | (0, 0, 3.5) |
| `G4_P_B_BASE` | (6, 0, 0) |
| `G4_P_B_ROOF` | (6, 0, 3.5) |
| `G4_P_C_BASE` | (12, 0, 0) |
| `G4_P_C_ROOF` | (12, 0, 3.5) |

| Frame | Endpoints | Section |
|---|---|---|
| `G4_C1` | `G4_P_A_BASE` -> `G4_P_A_ROOF` | `G4_CONCRETE_COL` (concrete column) |
| `G4_C2` | `G4_P_B_BASE` -> `G4_P_B_ROOF` | `G4_STEEL_COL` (steel column) |
| `G4_C3` | `G4_P_C_BASE` -> `G4_P_C_ROOF` | `G4_CONCRETE_COL` (concrete column) |
| `G4_B1` | `G4_P_A_ROOF` -> `G4_P_B_ROOF` | `G4_CONCRETE_BEAM` (concrete beam) |
| `G4_B2` | `G4_P_B_ROOF` -> `G4_P_C_ROOF` | `G4_CONCRETE_BEAM` (concrete beam) |

Base restraints: `G4_P_A_BASE`, `G4_P_B_BASE`, `G4_P_C_BASE` — all six DOF
fixed. No other restraints.

### Materials and design properties (exact)

**Concrete — `G4_CONCRETE`:**

| Property | Value |
|---|---:|
| f'c | 28,000 kN/m2 (28 MPa) |
| Ec | 24,870,000 kN/m2 (24.87 GPa) — derived from ACI 318-19 Eq. 19.2.2.1.b, `Ec = 4700*sqrt(f'c in MPa)` for normalweight concrete: `4700*sqrt(28) = 24,870 MPa`; do not substitute a different rounding |
| Poisson's ratio | 0.2 |
| Thermal coefficient | 1e-5 /C |
| Lightweight concrete | No |

**Rebar material — longitudinal and transverse/shear, both `A615Gr60`.**
Use ETABS's built-in rebar material `A615Gr60` (ASTM A615 Grade 60) for
**both** the longitudinal flexural reinforcement and the transverse/shear
(tie/stirrup) reinforcement in every concrete member — the same real,
named ASTM designation for both, not two different ad hoc numbers. This
replaces an earlier draft of this page that stated a standalone "fy = 420
MPa" figure not tied to any named standard; `A615Gr60`'s actual properties
(Fy = 413.7 MPa / 60 ksi nominal, Fu = 620.5 MPa / 90 ksi nominal, per ASTM
A615) are what governs, and must be confirmed from the ETABS material
definition (not assumed) and recorded in the evidence table, the same way
this page already requires for the steel wide-flange material below.

**Concrete cover — 38 mm (1.5 in), beams and columns alike.** Per ACI
318-19 Table 20.5.1.3.1, cast-in-place concrete not exposed to weather or
in contact with ground, using bars #11 and smaller: minimum clear cover is
1.5 in (38.1 mm, use 38 mm). Enter this value explicitly in the ETABS
concrete frame design preferences' clear-cover fields for both beams and
columns — do not leave it at whatever ETABS's own default happens to be;
set it to 38 mm and confirm the entered value is what is reported back.

**Reinforcement pattern, tie data, and Design vs. Check mode:**

- Design/Check mode: **Design** for every one of `G4_C1`, `G4_C2` (steel —
  see AISC equivalent below), `G4_C3`, `G4_B1`, `G4_B2`. Design mode has
  ETABS determine required reinforcement/section, which is what
  `get_concrete_beam_design_summary`/`get_concrete_column_design_summary`/
  `get_steel_design_summary` report; Check mode (verifying a pre-specified
  section/rebar against demand) is a different, unrelated workflow and is
  not used here.
- Column reinforcement configuration (`G4_C1`, `G4_C3`): **Rectangular**
  pattern, ETABS's default **uniform/symmetric** longitudinal bar
  distribution (do not hand-pick a specific corner/side bar count — Design
  mode determines the required total area within this pattern).
- Confinement type (`G4_C1`, `G4_C3`): **Ties** (not spiral — these are
  rectangular, not circular/spiral columns).
- Record the actual reinforcement-pattern and tie-spacing/configuration
  fields from the ETABS overwrites dialog for each concrete member in the
  evidence table, since "default" is only reproducible if what the default
  actually contains is recorded.

**Section design parameters (concrete and steel columns):** unbraced
length factors (L1/L2) and the effective length factor (K) are left at
ETABS's **auto-calculated** default (based on member connectivity and the
selected code's provisions) for every column — no manual override on
`G4_C1`, `G4_C2`, or `G4_C3`. Record the actual auto-calculated K and
unbraced-length values ETABS reports for each column in the evidence
table, since these materially affect P-M design and must not be assumed
equal to 1.0/full length without checking.

**Steel — custom material `G4_STEEL`, not the built-in library entry.**
The first pass of this page used ETABS's built-in `A992Fy50` material
without independently verifying every property it actually contains for a
given ETABS build. To remove that dependency, define a custom material
with these exact, independently-sourced values (converted from the
standard ASTM A992 / AISC nominal properties in ksi/pcf to this
repository's canonical kN-m-C units) instead:

| Property | Value | Source |
|---|---:|---|
| E | 199,948,000 kN/m2 (199,948 MPa) | `29,000 ksi * 6.894757 = 199,948 MPa` (AISC nominal steel E) |
| Fy | 344,738 kN/m2 (344.74 MPa) | `50 ksi * 6.894757 = 344.74 MPa` (ASTM A992 minimum Fy, "Fy50") |
| Fu | 448,159 kN/m2 (448.16 MPa) | `65 ksi * 6.894757 = 448.16 MPa` (ASTM A992 minimum Fu) |
| Poisson's ratio | 0.3 | Standard value for structural steel (not concrete's 0.2 — do not reuse that value here) |
| Thermal coefficient | 1.17e-5 /C | Standard structural-steel value (`6.5e-6 /F` converted) |
| Mass per unit volume | 7,850 kg/m3 | Standard steel density |
| Weight per unit volume | 76.98 kN/m3 | `7850 kg/m3 * 9.80665 m/s2 = 76,982 N/m3 = 76.98 kN/m3` |

If a future revision of this page instead uses ETABS's built-in
`A992Fy50` library entry for convenience, every property in the table
above must be read back from that entry and confirmed to match (or the
discrepancy recorded) before design — do not assume the built-in entry
matches this table without checking.

### Sections (exact, no substitution)

| Section | Definition |
|---|---|
| `G4_CONCRETE_COL` | Rectangular, 400 mm x 400 mm, `G4_CONCRETE` |
| `G4_CONCRETE_BEAM` | Rectangular, 300 mm x 600 mm, `G4_CONCRETE` |
| `G4_STEEL_COL` | **W14X90**, from ETABS's built-in AISC US shapes
  section-property file, material `G4_STEEL` (the custom material defined
  above). This is an exact AISC designation — do not substitute "nearest
  available" if it is somehow missing from a given ETABS installation's
  shape database; if it is missing, stop and record that as a blocker
  rather than substituting a different section. |

### Loads (exact patterns, cases, magnitudes, directions)

| Pattern | Type | Self-weight multiplier |
|---|---|---:|
| `G4_DEAD` | Dead | 1.0 |
| `G4_LIVE` | Live | 0.0 |
| `G4_LAT` | Other | 0.0 |

| Load | Pattern | Application | Magnitude | Direction |
|---|---|---|---:|---|
| Superimposed dead | `G4_DEAD` | Uniformly distributed frame load on `G4_B1` and `G4_B2` | 10 kN/m | Global -Z (downward), in addition to ETABS's automatic self-weight from the 1.0 self-weight multiplier |
| Live | `G4_LIVE` | Uniformly distributed frame load on `G4_B1` and `G4_B2` | 8 kN/m | Global -Z (downward) |
| Lateral | `G4_LAT` | Single point load at joint `G4_P_B_ROOF` only (the middle column's roof joint) — deliberately not distributed across all three roof joints, to keep load application unambiguous | 30 kN | Global +X |

| Case | Type | Loads |
|---|---|---|
| `G4_DEAD_CASE` | Linear static | `G4_DEAD`, scale 1.0 |
| `G4_LIVE_CASE` | Linear static | `G4_LIVE`, scale 1.0 |
| `G4_LAT_CASE` | Linear static | `G4_LAT`, scale 1.0 |

### Combinations — `G4_COMBO1` through `G4_COMBO6`, deterministic fixture strength combinations

**These are not presented as a complete or code-certified ASCE 7 load
combination set.** `G4_LAT` is a generic `Other`-type load pattern, not a
code-classified Wind or Seismic pattern, so ETABS would not treat it with
any code-specific combination rules (redundancy factors, overstrength,
simultaneous direction requirements, etc.) even if auto-generated
combinations were used. The six combinations below use ASCE-7-style LRFD
load *factors* (1.4D, 1.2D+1.6L, 1.2D+1.0L±1.0(lateral), 0.9D±1.0(lateral))
purely to give this fixture's members realistic, non-trivial, code-typical
factored strength-level demand for design-summary comparison purposes —
they are deterministic **fixture strength combinations**, not a claim that
this model satisfies ASCE 7 load-combination requirements for an actual
project. Both ACI 318-19 and AISC 360-16 design in this fixture use the
same six, added by hand rather than relying on any auto-generated default
set:

| Combination | Terms |
|---|---|
| `G4_COMBO1` | `1.4 * G4_DEAD_CASE` |
| `G4_COMBO2` | `1.2 * G4_DEAD_CASE + 1.6 * G4_LIVE_CASE` |
| `G4_COMBO3` | `1.2 * G4_DEAD_CASE + 1.0 * G4_LIVE_CASE + 1.0 * G4_LAT_CASE` |
| `G4_COMBO4` | `1.2 * G4_DEAD_CASE + 1.0 * G4_LIVE_CASE - 1.0 * G4_LAT_CASE` |
| `G4_COMBO5` | `0.9 * G4_DEAD_CASE + 1.0 * G4_LAT_CASE` |
| `G4_COMBO6` | `0.9 * G4_DEAD_CASE - 1.0 * G4_LAT_CASE` |

Combinations 3-6 cover both lateral directions so column design sees
combined axial+moment in both senses, not just one.

**Explicit combination selection (required step, both design runs):** after
defining the six combinations above, open Design > Concrete Frame Design >
Select Design Combinations and explicitly select **only**
`G4_COMBO1`-`G4_COMBO6` — deselect/exclude anything else, including any
combination ETABS may have auto-generated when the load patterns/cases were
defined. Repeat identically for Design > Steel Frame Design > Select Design
Combinations. Record the final selected-combination list from both dialogs
in the evidence table; if either list contains anything other than exactly
these six names, that is a defect to record, not a detail to silently
correct.

### Design preferences and overwrites (exact)

Use ETABS's **factory-default preferences** for `ACI 318-19` (concrete) and
`AISC 360-16` (steel) exactly as they appear when that code is first
selected, **except** for the explicit, deliberate settings this page
requires above (38 mm cover, `A615Gr60` rebar material for both
longitudinal and transverse reinforcement, Rectangular/uniform/Ties column
configuration, Design mode, auto K-factors/unbraced lengths, and the
explicit six-combination selection) — do not change any *other* preference
field from its default. Apply **zero member-specific overwrites beyond
those explicit settings** to any of `G4_C1`, `G4_C2`, `G4_C3`, `G4_B1`,
`G4_B2`. Record the complete `get_design_preferences` output (or the full
GUI preferences/overwrites dialog contents — not only the active
design-code names) in the evidence table as confirmation of every field
actually used, not just the ones this page called out explicitly —
"default" is only reproducible if what the default actually contains is
recorded, since defaults can change between ETABS builds.

Build this once, either through the MCP `create_model` tool chain (preferred,
since it also re-exercises the creation tools — noting `assign_load` only
supports `objectType: point` or `objectType: area` as of this cycle, so the
two frame distributed loads above must be applied directly in the ETABS GUI
even if the rest of the model is built via MCP tools) or directly in the
ETABS GUI; either is acceptable for G4 specifically, because unlike G5 this
gate's independence requirement is about the *design engine* (GUI vs.
API-read design results from the same analysis), not about the model-build
method.

## Workflow A — Concrete beam parity (`G4_B1`, `G4_B2`)

1. With G4 open in ETABS, run analysis, then run concrete design from the
   GUI (Design menu > Concrete Frame Design > Start Design/Check).
2. Open the concrete beam design detail for `G4_B1` in the GUI (right-click
   the member > Interactive Design, or Display > Design Info). Record: the
   governing top/bottom/major-shear/torsion combinations, every reported
   reinforcement area, and any ETABS warning/error text.
3. Through this server, with the same model open: `run_design` with
   `type: concrete`, poll `get_design_status` to `succeeded`, then call
   `get_concrete_beam_design_summary` with `frameName: "G4_B1"`.
4. Compare field by field using the template below. Repeat for `G4_B2`.

## Workflow B — Concrete column parity (`G4_C1`, `G4_C3`)

1. Same GUI concrete design run as Workflow A step 1 (one design run covers
   both beams and columns).
2. Open the concrete column design detail for `G4_C1` in the GUI. Record:
   `MyOption` context (i.e. what ETABS's GUI shows for design option/status),
   location, PMM/major-shear/minor-shear governing combinations, PMM ratio,
   and all three reported reinforcement areas.
3. Through this server: `get_concrete_column_design_summary` with
   `frameName: "G4_C1"` (same completed `type: concrete` design job as
   Workflow A). Repeat for `G4_C3`.

## Workflow C — Steel column parity (`G4_C2`)

1. Run steel design from the GUI (Design menu > Steel Frame Design > Start
   Design/Check). This is a separate design job from concrete, per
   `design-jobs.md` — expect a second `run_design` with `type: steel`.
2. Open the steel design detail for `G4_C2` in the GUI. Record: designed
   section, status, governing PMM and shear combinations, and PMM, axial,
   major/minor moment, and major/minor shear ratios.
3. Through this server: `run_design` with `type: steel`, poll to
   `succeeded`, then `get_steel_design_summary` with `frameName: "G4_C2"`.

## Comparison template (fill one row set per member; do not average or omit fields)

| Member | Field | ETABS GUI value | MCP tool value | Match? | Notes |
|---|---|---|---|---|---|
| (model) | Concrete design code active | | | | Must read `ACI 318-19` |
| (model) | Steel design code active | | | | Must read `AISC 360-16` |
| (model) | Concrete design preferences (full field set, not just code name) | | | | Record verbatim; must be unmodified defaults except the explicit settings this page requires |
| (model) | Steel design preferences (full field set, not just code name) | | | | Record verbatim; must be unmodified defaults except the explicit settings this page requires |
| (model) | Longitudinal rebar material (`A615Gr60`) — actual Fy/Fu as read from ETABS | | n/a (record from ETABS material definition) | | Do not assume the library values; confirm |
| (model) | Transverse/shear rebar material (`A615Gr60`) — actual Fy/Fu as read from ETABS | | n/a (record from ETABS material definition) | | Do not assume the library values; confirm |
| (model) | Concrete cover, beams and columns (38 mm / 1.5 in) | | | | Must match ACI 318-19 Table 20.5.1.3.1 assumption stated on this page |
| (model) | Column bar arrangement pattern (Rectangular/uniform) | | | | |
| (model) | Tie/confinement reinforcement data | | | | |
| (model) | Design vs. Check mode, all 5 members | | | | Must read Design for `G4_C1`, `G4_C2`, `G4_C3`, `G4_B1`, `G4_B2` |
| (model) | K-factors / unbraced lengths, `G4_C1`/`G4_C2`/`G4_C3` | | | | Record actual auto-computed values, not "auto" as a placeholder |
| (model) | `G4_STEEL` E / Fy / Fu / Poisson's ratio / thermal coefficient / mass and weight per unit volume, as used | | n/a (record from ETABS material definition) | | If the built-in `A992Fy50` was used instead, record and reconcile every property here per the fallback note above |
| (model) | Concrete design combination selection list (Design > Concrete Frame Design > Select Design Combinations) | | n/a | | Must be exactly `G4_COMBO1`-`G4_COMBO6`, nothing more or fewer |
| (model) | Steel design combination selection list (Design > Steel Frame Design > Select Design Combinations) | | n/a | | Must be exactly `G4_COMBO1`-`G4_COMBO6`, nothing more or fewer |
| G4_B1 | Governing top combo | | | | |
| G4_B1 | Governing bottom combo | | | | |
| G4_B1 | Governing major-shear combo | | | | |
| G4_B1 | Governing torsion combo | | | | |
| G4_B1 | Top/bottom/shear/torsion reinforcement areas | | | | Compare each reported area individually, not a sum |
| G4_B2 | (repeat all of the above) | | | | |
| G4_C1 | Design option / status | | | | |
| G4_C1 | Governing PMM combo | | | | |
| G4_C1 | Governing major/minor shear combo | | | | |
| G4_C1 | PMM ratio | | | | |
| G4_C1 | Reinforcement areas (all three reported) | | | | |
| G4_C3 | (repeat all of the above) | | | | |
| G4_C2 | Designed section | | | | |
| G4_C2 | Status | | | | |
| G4_C2 | Governing PMM / shear combos | | | | |
| G4_C2 | PMM, axial, major/minor moment, major/minor shear ratios | | | | |

**Tolerance:** the MCP tools read the same ETABS design engine's output
tables via API rather than re-deriving results, so an exact string/numeric
match is expected for every field, not an approximate one. Any mismatch
(different governing combo name, a ratio differing beyond floating-point
display rounding, a missing/extra reinforcement value) is a defect, not a
tolerance failure, and must be filed in the remediation backlog with the
exact field and both values.

## Status

**Blocked — no ETABS access in this session.** The procedure and template
above are complete and ready to execute. This gate requires a release tester
with licensed ETABS 22.x to run all three workflows on G4, archive the filled
template under `docs/wiki/evidence/gui-parity/`, and have a licensed
structural engineer review any mismatch before Phase 7's design-summary tools
can be considered to have GUI parity.
