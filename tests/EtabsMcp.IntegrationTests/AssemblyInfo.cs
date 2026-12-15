// Parallelization is no longer disabled assembly-wide. Real-ETABS/COM-interop test
// classes are serialized instead via [Collection("ETABS Live")], defined in
// EtabsLiveCollectionDefinition.cs with DisableParallelization = true scoped to that
// collection. See docs/wiki/development-log.md, 2026-07-12, for why serialization is
// required at all: parallel ETABS attaches previously caused an ETABS RPC failure.
