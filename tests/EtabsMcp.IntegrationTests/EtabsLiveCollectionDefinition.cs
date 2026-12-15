namespace EtabsMcp.IntegrationTests;

/// <summary>
/// Serializes every test that touches a real ETABS instance or COM interop, whether
/// it starts/owns that instance (Environment=SelfHostedEtabs) or attaches to one the
/// developer already has running (Environment=RequiresRunningEtabs). ETABS cannot
/// safely serve concurrent callers -- see docs/wiki/development-log.md, 2026-07-12
/// ("Serialized the integration-test assembly after parallel attaches caused an ETABS
/// RPC failure") -- so all classes carrying [Collection("ETABS Live")] run one at a
/// time relative to each other.
///
/// This collection is deliberately scoped to real-ETABS/COM test classes only. It
/// replaces the prior assembly-wide `[assembly: CollectionBehavior(DisableTestParallelization = true)]`,
/// which serialized the entire integration-test assembly (including SDK-only,
/// ETABS-free tests) to work around the same hazard. Test classes that do not touch
/// real ETABS or COM interop are free to run in parallel with each other and with
/// other (non-"ETABS Live") collections.
/// </summary>
[CollectionDefinition("ETABS Live", DisableParallelization = true)]
public sealed class EtabsLiveCollectionDefinition
{
}
