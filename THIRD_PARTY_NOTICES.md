# Third-Party Notices

This repository depends on the following direct NuGet packages (verified from `.csproj` files in this repository). All direct dependencies use permissive open-source licenses compatible with the MIT License.

| Package | Version | Used By | License | Project URL |
| --- | --- | --- | --- | --- |
| `Microsoft.Extensions.Hosting` | `10.0.10` | `EtabsMcp.Server` | MIT | https://dot.net/ |
| `ModelContextProtocol` | `2.2.0` | `EtabsMcp.Server`, `EtabsMcpBenchmark` | MIT | https://github.com/modelcontextprotocol/csharp-sdk |
| `Microsoft.NET.Test.Sdk` | `17.8.0` | Test projects | MIT | https://github.com/microsoft/vstest |
| `xunit` | `2.9.3` | Test projects | Apache-2.0 | https://github.com/xunit/xunit |
| `xunit.runner.visualstudio` | `2.5.3` | Test projects | Apache-2.0 | https://github.com/xunit/visualstudio.xunit |
| `coverlet.collector` | `6.0.0` | `EtabsMcp.Tests` | MIT | https://github.com/coverlet-coverage/coverlet |

## External Proprietary Runtime Interop (Not Bundled)

- **CSI ETABS OAPI (`ETABSv1.dll`)** — Proprietary software owned by Computers and Structures, Inc. (CSI). **Not distributed in this repository.** Referenced externally at compile time and runtime via `ETABS_INSTALL_DIR` from the user's own validly licensed local ETABS installation.
