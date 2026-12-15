# Frame Design Jobs

`run_design` accepts exactly `concrete` or `steel` and returns a server-owned
asynchronous job identifier. It requires an open model and fresh analysis
results for the current model revision. Only one design job may run at a time.
While it runs, the shared session is `designing`; the existing session gate
rejects concurrent analysis and model-edit operations before their ETABS calls.
If ETABS disconnects or the connection is lost while the native call fails,
the session remains `disconnected` or `connection_lost` and the server job is
recorded as `failed`; lifecycle teardown is never reported as design success.
If a reconnect and model open complete before a delayed failure reaches the
server, the original job still becomes `failed` and the recovered session is
left unchanged.

`get_design_status` reports the server job state, timestamps, error text, and
the matching ETABS `GetResultsAvailable()` value after a completed native call.
While the job is running, result availability is `null`; a succeeded job with
`results_available: false` means `StartDesign()` returned successfully but
ETABS did not report usable design results.

The ETABS 22 adapter calls only these verified methods:

| Design type | Start | Availability |
|---|---|---|
| `concrete` | `cDesignConcrete.StartDesign(): int` | `cDesignConcrete.GetResultsAvailable(): bool` |
| `steel` | `cDesignSteel.StartDesign(): int` | `cDesignSteel.GetResultsAvailable(): bool` |

Nonzero `StartDesign()` return codes use the standard `API_CALL_FAILED`
mapping. The tools reuse the analysis operating-mode permission; they do not
claim native ETABS progress, overwrite access, wall or slab design,
design-code configuration, or GUI parity.

## Steel frame summaries

`get_steel_design_summary` reads the ETABS steel design summary for one exact
frame object. It requires an open model and rejects requests while a design job
is running. The server calls `cDesignSteel.GetSummaryResults_3` with object
selection and returns the ETABS design orientation, designed section, status,
governing PMM and shear combinations, and PMM, axial, major/minor moment, and
major/minor shear ratios.
Ratios are dimensionless values with unit `ratio`.

ETABS no-record responses map to `NO_RESULTS`; nonzero API failures map through
the standard error contract. The adapter refuses malformed results when any
ETABS output array is not aligned to the reported record count.

Every returned row sets `requires_engineer_review: true`. The tool is
read-only and is not design approval. Concrete, wall, and slab summaries,
overwrites, undesigned-member reasons, live ETABS validation, and G4
member-by-member GUI-parity acceptance remain out of scope.

## Concrete beam summaries

`get_concrete_beam_design_summary` reads the ETABS concrete-beam design
summary for one exact frame object. It requires an open model and rejects
requests while a design job is running. The server calls
`cDesignConcrete.GetSummaryResultsBeam_2` with object selection and returns
the ETABS frame name, location, governing top/bottom/major-shear/torsion
combinations, all reported reinforcement areas, and ETABS error and warning
summaries. Locations are canonical metres (`m`); every reinforcement area is
canonical square metres (`m2`).

ETABS no-record responses map to `NO_RESULTS` before any output array is
indexed, so zero-record ETABS responses may carry null arrays safely. Nonzero
API failures map through the standard error contract. For a positive record
count, the adapter refuses any null or non-aligned ETABS output array before
indexing it.

Every returned row sets `requires_engineer_review: true`. This read-only tool
is not design approval: live ETABS execution, GUI parity, and licensed
structural-engineer approval remain unverified. Concrete column/wall/slab
summaries, overwrite reads, design-code configuration, and batch queries are
not exposed.

## Concrete column summaries

`get_concrete_column_design_summary` reads the ETABS concrete-column design
summary for one exact frame object. It requires an open model and rejects
blank or wildcard frame names and requests while a design job is running. The
server calls `cDesignConcrete.GetSummaryResultsColumn` with object selection.
For every ETABS record it returns the raw integer `MyOption` as
`design_option`, location in canonical metres (`m`), PMM/major-shear/
minor-shear governing combinations, PMM ratio as `ratio`, the three reported
reinforcement areas in canonical square metres (`m2`), and ETABS error and
warning summaries. The server does not infer undocumented `MyOption` meaning.

ETABS no-record responses map to `NO_RESULTS` before any output array is
indexed, so zero-record ETABS responses may carry null arrays safely. Nonzero
API failures map through the standard error contract. For a positive record
count, the adapter refuses any null or non-aligned ETABS output array before
indexing it as `API_CALL_FAILED`.

Every returned row sets `requires_engineer_review: true`. This read-only tool
is not design approval: the method signature is verified locally, but live
ETABS execution, GUI parity, and licensed structural-engineer approval remain
unverified. Concrete beam/wall/slab changes, overwrite reads, design-code
configuration, design execution, GUI automation, and batch queries are not
part of this summary contract.
