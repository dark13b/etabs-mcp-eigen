# Contributing to ETABS MCP Server

Thank you for contributing to **ETABS MCP Server**. Because this project interfaces with structural engineering software via local Windows COM, every contribution must uphold strict **safety**, **engineering honesty**, and **IP/privacy hygiene** standards.

## Non-Negotiable Ground Rules

1. **Never commit proprietary CSI files.** Never add `ETABSv1.dll`, `CSiAPIv1.dll`, any `CSi*.dll`, CSI `.chm`/HTML manuals, or installers.
2. **Never commit real project models or client data.** Never add `.EDB`, `.$et`, `.e2k`, `.ebk`, `.OUT`, `.LOG`, `.msh`, `.Y*`, `.K_*`, real building names, or real project coordinates. Use synthetic data only.
3. **Never weaken safe defaults.** Preserve `InspectOnly` as the default mode, explicit confirmation tokens + human approval gate for mutations, `PathAllowlist`, zero outbound network calls, and sanitized `audit.jsonl`.
4. **Be honest about engineering limits.** Never fabricate or silently default missing engineering values; return truthful structured errors (such as `NATIVE_OAPI_UNSUPPORTED`).

## How to Contribute Without an ETABS License

You do **not** need CSI ETABS installed to work on `EtabsMcp.Domain`, `EtabsMcp.Application`, `EtabsMcp.Tests` (**274** ETABS-free tests), documentation, or CI workflows:

```powershell
dotnet restore tests/EtabsMcp.Tests/EtabsMcp.Tests.csproj
dotnet build tests/EtabsMcp.Tests/EtabsMcp.Tests.csproj --configuration Release --no-restore
dotnet test tests/EtabsMcp.Tests/EtabsMcp.Tests.csproj --configuration Release --no-build --filter "Category!=RequiresEtabs"
```

## Contributing With Local ETABS 22.7 (Windows x64)

1. Install [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) matching [global.json](global.json).
2. Set `ETABS_INSTALL_DIR` if ETABS is not in `C:\Program Files\Computers and Structures\ETABS 22`.
3. Build and run all offline tests (does not launch ETABS GUI):
   ```powershell
   dotnet restore EtabsMcp.sln
   dotnet build EtabsMcp.sln --configuration Release --no-restore
   dotnet test EtabsMcp.sln --configuration Release --no-build --filter "Category!=RequiresEtabs"
   ```
4. For live ETABS testing, use disposable synthetic models only — never point tests at real client models.

## Pull Request Process

1. Fork the repository and branch from `main`.
2. Add unit or contract tests for every code change.
3. Run `bash tools/security-scan.sh` (via Git Bash or WSL on Windows) and verify zero personal paths, client names, or secrets appear in your diff.
4. Complete the Pull Request template, including whether live ETABS verification was run.

## Code of Conduct & License

Participation is governed by [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md). Contributions are licensed under the [MIT License](LICENSE).
