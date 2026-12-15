# Release and Packaging

## Windows x64 package

Build the server package from a repository checkout with:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\publish-win-x64.ps1
```

The script clears and recreates the ignored
`tools\artifacts\publish\win-x64\` directory using:

```text
dotnet publish src\EtabsMcp.Server\EtabsMcp.Server.csproj --configuration Release --runtime win-x64 --self-contained true --output tools\artifacts\publish\win-x64
```

The host must launch `EtabsMcp.Server.exe` from that complete directory. The
release output includes the executable, managed entry assembly, runtime
configuration, and .NET runtime files. It does **not** include CSI's
proprietary `ETABSv1.dll` — redistributing that file is not covered by an
ETABS license, so the build no longer copies it (`<Private>false</Private>`
on the `ETABSv1` reference in `EtabsMcp.Etabs.csproj`). `EtabsAssemblyResolver`
(`src/EtabsMcp.Etabs/EtabsAssemblyResolver.cs`) resolves it at process start
from the user's own licensed installation: first `ETABS_INSTALL_DIR` if set,
then `C:\Program Files\Computers and Structures\ETABS*`. The publish script
now asserts `ETABSv1.dll` is **absent** from the output, inverted from the
previous "required file" check, to catch any regression of that setting.

Before clearing an existing output directory, the script verifies the fixed
`tools\artifacts\publish\win-x64\` path and all existing descendants are
regular filesystem entries. It refuses junctions, other reparse points, and
unavailable entries, including a broken junction, rather than traversing them.

## Compatibility boundary

This package is supported only on Windows x64 with licensed ETABS 22.x
installed for the launching user. Self-contained means the target does not
need a separately installed .NET runtime; it does not bundle ETABS, a CSI
license, ETABS model files, or host credentials.

The package build has been executed on the development machine and its
required launch files were inspected. Clean-machine validation remains a
release gate: it must install the complete package on a separate Windows x64
machine with ETABS 22.x, configure a writable data root, and complete the
official stdio-client initialization without relying on a local .NET runtime.

## Out of scope

No installer, auto-update mechanism, code signing, or non-Windows runtime is
provided by this publish path.

## Regenerating the Self-Contained Package

No prebuilt binaries are checked into this repository. To generate a fresh
self-contained `.NET 10` `win-x64` package locally (without bundling CSI's
`ETABSv1.dll`):

```powershell
cd "C:\path\to\etabs-mcp"
git log -1 --format=%H
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\publish-win-x64.ps1
Get-Item .\tools\artifacts\publish\win-x64\EtabsMcp.Server.exe | Select-Object LastWriteTime
```
