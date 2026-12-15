using System.Runtime.CompilerServices;

// The revision-advance helper (SessionStateMachine.NextRevision) is internal on purpose:
// it is application-layer bookkeeping and is not part of the public MCP surface.
// Unit tests need direct access to it to pin its fallback behaviour.
[assembly: InternalsVisibleTo("EtabsMcp.UnitTests")]
[assembly: InternalsVisibleTo("EtabsMcp.Tests")]
