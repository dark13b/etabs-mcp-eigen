# Token-efficient result contracts — 2026-08-21

This page records the model-facing result API phase on
`codex/token-efficiency-modernization-20260821`. It exposes stable opaque result
handles, deterministic summaries, bounded compact pages, explicit full pages,
and one generic `get_result_page` tool. The business result contracts, text
transport, permissions, ETABS reads, and engineering precision remain stable;
the outer response now uses the native MCP `CallToolResult` contract.

## Public contract

Result-heavy analysis and design tools now accept the bounded `detail` enum:

- `summary` is the default and returns one small deterministic reduction.
- `compact` returns one deterministic `table` with `columns`, optional `units`,
  and positional `rows`, default 25 and maximum 100 rows.
- `full` is explicit and remains paginated, with the existing maximum of 200
  rows. It does not disable `MaxStructuredResponseBytes` or native row limits.

Every successful result response contains one `result_id`, one `kind`, one
`total`, and one `detail`. Summary responses contain a typed engineering
reduction; compact responses contain one bounded `table`, while full responses
contain bounded typed `items`. Both paged modes use an opaque `next_cursor`
when more rows remain. Cursors are bound to the result handle and detail mode,
not to model metadata or authorization.

`get_result_page` accepts a previously returned handle and never reruns ETABS.
It resolves the stored family, applies the same effective permission as the
originating tool, rebuilds the current session binding, and returns explicit
not-found, expired, stale, model-mismatch, or type-mismatch errors. A normal
query may reread ETABS after cache expiry; an explicit handle never silently
regenerates a result.

## Compact table contract

Compact serialization is a presentation-layer change. The canonical Result
Store keeps the original typed DTOs and their `CanonicalValue` objects. The
compact page projects those DTOs directly to a positional table:

```json
{
  "detail": "compact",
  "result_id": "res_aaaaaaaaaaaaaaaaaaaaaa",
  "kind": "frame_forces",
  "total": 1,
  "table": {
    "columns": ["object_name", "object_station", "element_name", "element_station", "case", "step_type", "step_number", "p", "v2", "v3", "t", "m2", "m3"],
    "units": {"object_station": "m", "element_station": "m", "p": "kN", "v2": "kN", "v3": "kN", "t": "kN-m", "m2": "kN-m", "m3": "kN-m"},
    "rows": [["B1", 0, "E1", 0, "COMB1", "Step", 1, -120, 14, 2, 0, 3, 42]]
  }
}
```

Column names follow the existing snake-case JSON naming policy; engineering
symbols such as `p`, `v2`, and `m3` remain short and understandable. The 13
explicit family mappers use the actual DTO fields in fixed order:

- Base reactions, joint displacements, joint reactions, and frame forces retain
  their case/step/object provenance and all represented engineering values.
- Area forces and shell stresses retain every represented force, stress, angle,
  and provenance field.
- Pier forces, spandrel forces, story drifts, and modal participation retain
  their represented story/location, drift/coordinate, or modal fields.
- Steel, concrete-beam, and concrete-column design retain all DTO status,
  combination, ratio, reinforcement, location, and diagnostic fields except
  the repeated `requires_engineer_review` row flag.

Each row has exactly `columns.length` cells. Canonical values become numeric
cells, while one `units` entry is emitted per canonical column. Units are
checked across the page; inconsistent units fail with `INVALID_UNITS`, and no
automatic conversion is attempted. Nullable values remain explicit `null`
cells. Empty compact pages still emit their fixed columns with `rows: []` and
omit `units` when there are no observed canonical values.

The mapper does not round, truncate, cast to `float`, rewrite numeric notation,
or stringify numeric/enum cells. Row order, result IDs, permissions, cursor
binding, response-size guards, and handle retrieval are unchanged. The same
presentation service is used by the originating query and `get_result_page`.

## Filtered compact drilldown

`get_result_page` is the bounded drilldown path over the original typed result
handle. It never reruns ETABS, creates a derived result ID, or inserts a second
canonical store entry. The originating tool still returns the existing summary
and handle; drilldown is an explicit follow-up view:

```json
{
  "resultId": "res_aaaaaaaaaaaaaaaaaaaaaa",
  "detail": "compact",
  "columns": ["object_name", "object_station", "case", "m3"],
  "rankBy": "m3",
  "rank": "max_abs",
  "top": 5
}
```

Filtering is exact-match only. Object, element, case, story, direction,
label, step type, and station/location identifiers use trimmed,
case-insensitive normalization; raw design `status` values use trimmed,
case-sensitive comparison. No wildcards, contains, regex, expressions, or
user-defined predicates are accepted. Numeric ranges are finite and inclusive,
use the canonical units already represented by the result, and reject
`min > max`.

The useful filter dimensions are family-aware: base/joint/frame/area/shell
results expose their represented object/element/case/step fields; frame forces
also expose object and element station ranges; pier/spandrel results expose
story, label, case, and textual location; story drifts expose story, case,
step, direction, and label; modal participation exposes case, step, and mode
ranges; steel design exposes frame name through `objectName` and raw status;
concrete beam/column design expose frame name and numeric location ranges.
Unsupported dimensions fail with `INVALID_FILTER` instead of being ignored.

Compact `columns` are validated against the same family mapper that serializes
the table. Requested order is preserved, duplicates and unknown names are
rejected, and at most 32 columns may be projected. `units` contains only the
selected canonical columns; nullable cells remain explicit `null` values.
Projection is compact-only, and summary/full requests with drilldown options
are rejected to keep those contracts unambiguous.

`rankBy` is an explicit numeric allowlist from the family mapper. `natural`
preserves canonical order, `max` and `min` sort algebraically, and `max_abs`
sorts by magnitude while returning the original signed value. `top` is bounded
to 1–100, is applied after filtering, and defaults to 10 when `rankBy` is
present. NaN values are excluded from ranked candidates but remain unchanged
in natural views. Equal ranked values use canonical row index as the final
tie-breaker. Ranking never mutates the stored row order.

Filtered responses expose `source_total`, `matched_total`, and `total`, where
the first is the canonical row count, the second is the count after filters
and before top/ranking candidate selection, and the last is the final view
count. These members are omitted for ordinary unfiltered pages. Paged cursors
bind to the result ID, detail, normalized filter, projected column order,
rank, rank column, top, and offset through a compact cryptographic fingerprint;
reusing a cursor with any changed query returns `INVALID_CURSOR`.

## Summary semantics

Component summaries select the maximum absolute magnitude from canonical
full-precision values. The original signed value is retained as `value` and its
magnitude is separately exposed as `absolute_value`. Equal absolute values keep
the first row in canonical order, which is deterministic and covered by tests.
Provenance is included only where the DTO represents it: case/combination,
object or element, station, story, label, location, direction, mode, step, and
coordinates as applicable.

Story drift reports the signed controlling ratio and available point data.
Modal participation reports represented mode count, period range, and maximum
cumulative participating ratios. Design summaries use only ETABS-returned
fields, including exact status counts, represented utilization/reinforcement
extrema, governing combinations, and diagnostic row counts.

No summary applies a building-code acceptance limit or invents PASS/FAIL or
IRREGULAR conclusions. `RequiresEngineerReview: true` is normalized before
design rows enter the canonical store, so original query, cache hit, summary,
compact, full, and handle retrieval paths preserve the warning.

## Measurements

Token counts use the existing estimate `ceil(UTF-8 bytes / 4)`. The legacy byte
values are historical references and were not overwritten.

| Family | Legacy bytes | New summary bytes | Reduction |
|---|---:|---:|---:|
| Frame forces | 372,968 | 1,749 | 99.53% |
| Story drifts | 225,934 | 544 | 99.76% |
| Modal participation | 221,977 | 733 | 99.67% |
| Steel design | 514,064 | 946 | 99.82% |
| Concrete beam design | 939,624 | 1,131 | 99.88% |
| Concrete column design | 424,624 | 955 | 99.78% |

The compact matrix below compares the old object-per-row page with the new
table page. Values are complete serialized `ToolResponse` fixtures; token
counts are the estimate `ceil(UTF-8 bytes / 4)`, not exact tokenizer output.

| Family | 10 rows | 25 rows | 100 rows |
|---|---:|---:|---:|
| Frame forces | 3,829 -> 1,042 B; 958 -> 261 tokens; 72.79% | 9,257 -> 1,895 B; 2,315 -> 474 tokens; 79.53% | 36,520 -> 6,283 B; 9,130 -> 1,571 tokens; 82.80% |
| Story drifts | 2,418 -> 1,060 B; 605 -> 265 tokens; 56.16% | 5,731 -> 2,123 B; 1,433 -> 531 tokens; 62.96% | 22,211 -> 7,353 B; 5,553 -> 1,839 tokens; 66.89% |
| Modal participation | 2,476 -> 1,239 B; 619 -> 310 tokens; 49.96% | 5,805 -> 2,468 B; 1,452 -> 617 tokens; 57.48% | 22,434 -> 8,597 B; 5,609 -> 2,150 tokens; 61.68% |
| Steel design | 5,107 -> 1,544 B; 1,277 -> 386 tokens; 69.77% | 12,322 -> 2,759 B; 3,081 -> 690 tokens; 77.61% | 48,399 -> 8,836 B; 12,100 -> 2,209 tokens; 81.74% |
| Concrete beam design | 9,354 -> 2,226 B; 2,339 -> 557 tokens; 76.20% | 22,928 -> 3,770 B; 5,732 -> 943 tokens; 83.56% | 90,867 -> 11,559 B; 22,717 -> 2,890 tokens; 87.28% |
| Concrete column design | 4,206 -> 1,236 B; 1,052 -> 309 tokens; 70.61% | 10,055 -> 2,105 B; 2,514 -> 527 tokens; 79.07% | 39,369 -> 6,519 B; 9,843 -> 1,630 tokens; 83.44% |

Targeted drilldown measurements use the complete `ToolResponse` fixture and
the same `ceil(UTF-8 bytes / 4)` estimate:

| View | Existing compact 25 | Targeted view | Reduction |
|---|---:|---:|---:|
| Frame M3 max-absolute top-5 | 1,895 B | 553 B | 70.82% |
| Story X drift max-absolute top-5 | 2,123 B | 563 B | 73.48% |
| Modal mode 2–6 projection | 2,468 B | 509 B | 79.38% |
| Steel PMM top-10 | 2,759 B | 705 B | 74.45% |
| Concrete beam top-area top-10 | 3,770 B | 713 B | 81.09% |
| Concrete column PMM top-10 | 2,105 B | 711 B | 66.22% |

At 100 rows, the structural table breakdown is:

| Family | columns bytes | units bytes | rows bytes |
|---|---:|---:|---:|
| Frame forces | 126 | 108 | 5,746 |
| Concrete beam design | 460 | 403 | 10,353 |

The values above are complete serialized `ToolResponse` fixtures for 1,000
canonical rows. The largest measured summary response is 1,749 bytes; each
summary data payload is below the 8 KiB target and each complete response is
below the 12 KiB regression ceiling.

The starting brief records 80 tools, 39,399 `tools/list` bytes, and 15,427
input-schema bytes. The modernization measurement records 81 tools, 42,667
`tools/list` bytes, and 18,387 input-schema bytes. The catalog remains below
the 45,000-byte soft target. `structuredContent` remains disabled and no tool
advertises an output schema.

## Deferred work

The next isolated phase may add optional string dictionaries only if later
measurement shows repeated case/status/object strings dominate. Broader
server-side filters, `ToolResponse`/`_meta` optimization, tool-schema/search
optimization, timeout/outcome-unknown hardening, and final token gates remain
deferred. This phase does not add HTTP, MCP Tasks, a database, disk caching,
new ETABS calculations, autonomous design decisions, or permission changes.
