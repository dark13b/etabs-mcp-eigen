using System.Runtime.CompilerServices;

// Exposes internal test-only diagnostic accessors (see EtabsGateway's
// DebugCaptureOutputSelectionAsync) to the live-ETABS integration suite.
//
// EtabsGateway wraps the real ETABSv1 COM types directly and has no fake/mocked
// double, so anything taking a cSapModel remains live-test-only. The one
// exception is EtabsGateway.RunWithRestoredOutputSelection: it is deliberately
// free of ETABS COM types so the output-selection capture/apply/read/restore
// ordering -- and its exception-preservation contract -- can be asserted
// without a running ETABS instance. That is why the unit-test project is
// listed here as well.
[assembly: InternalsVisibleTo("EtabsMcp.IntegrationTests")]
[assembly: InternalsVisibleTo("EtabsMcp.UnitTests")]
