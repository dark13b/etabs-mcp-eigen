# Architecture

The planned implementation is a C#/.NET 10 x64 console application using the
official MCP C# SDK over stdio and a direct reference to `ETABSv1.dll`.

Core boundaries:

- MCP layer: schemas and typed tools.
- Safety/application layer: permissions, change sets, units, state, and audit.
- ETABS adapter: one serialized gateway with timeouts and return-code mapping.
- ETABS: CSI ETABS 22.7 local process.

The adapter must remain isolated from MCP types, and all API calls must pass
through the serialized gateway.

