[CmdletBinding()]
param(
    [bool]$ReadyToRun = $true,
    [string]$RuntimeFrameworkVersion = ''
)

$ErrorActionPreference = 'Stop'

function Get-PathComponentState
{
    param([Parameter(Mandatory)][string]$Path)

    try
    {
        $attributes = [System.IO.File]::GetAttributes($Path)
    }
    catch [System.IO.FileNotFoundException]
    {
        return 'Missing'
    }
    catch [System.IO.DirectoryNotFoundException]
    {
        return 'Missing'
    }
    catch
    {
        throw "Cannot inspect publish path component '$Path': $($_.Exception.Message)"
    }

    if (($attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
    {
        return 'ReparsePoint'
    }

    return 'Regular'
}

function Assert-NoReparsePointsInDirectory
{
    param([Parameter(Mandatory)][string]$Path)

    $state = Get-PathComponentState $Path
    if ($state -ne 'Regular')
    {
        throw "Publish cleanup requires a regular directory, but '$Path' is $state."
    }

    try
    {
        foreach ($entry in [System.IO.Directory]::EnumerateFileSystemEntries($Path))
        {
            $entryState = Get-PathComponentState $entry
            if ($entryState -ne 'Regular')
            {
                throw "Publish cleanup refuses reparse or unavailable entry '$entry'."
            }

            if ([System.IO.Directory]::Exists($entry))
            {
                Assert-NoReparsePointsInDirectory $entry
            }
        }
    }
    catch
    {
        throw "Cannot verify publish output '$Path' before cleanup: $($_.Exception.Message)"
    }
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repositoryRoot 'src\EtabsMcp.Server\EtabsMcp.Server.csproj'
$artifactsRoot = [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot 'tools\artifacts'))
$publishRoot = [System.IO.Path]::GetFullPath((Join-Path $artifactsRoot 'publish'))
$publishDirectory = [System.IO.Path]::GetFullPath((Join-Path $publishRoot 'win-x64'))

if (-not $publishDirectory.StartsWith("$artifactsRoot$([System.IO.Path]::DirectorySeparatorChar)", [System.StringComparison]::OrdinalIgnoreCase))
{
    throw "Publish output must remain under $artifactsRoot."
}

foreach ($component in @($PSScriptRoot, $artifactsRoot, $publishRoot, $publishDirectory))
{
    if ((Get-PathComponentState $component) -eq 'ReparsePoint')
    {
        throw "Publish output path contains a reparse point: $component"
    }
}

if (Test-Path -LiteralPath $publishDirectory)
{
    Assert-NoReparsePointsInDirectory $publishDirectory
    Remove-Item -LiteralPath $publishDirectory -Recurse -Force
}

$readyToRunArg = if ($ReadyToRun) { 'true' } else { 'false' }
$extraPublishArgs = @()
if (-not [string]::IsNullOrWhiteSpace($RuntimeFrameworkVersion))
{
    $extraPublishArgs += "-p:RuntimeFrameworkVersion=$RuntimeFrameworkVersion"
}

# ReadyToRun pre-compiles IL to native win-x64 code for faster cold start while
# preserving CoreCLR JIT fallback required by reflection-based MCP tool discovery
# (WithToolsFromAssembly) and CSI ETABSv1.dll COM interop. Native AOT is
# intentionally disabled.
& dotnet publish $projectPath `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    "-p:PublishReadyToRun=$readyToRunArg" `
    -p:PublishAot=false `
    @extraPublishArgs `
    --output $publishDirectory

if ($LASTEXITCODE -ne 0)
{
    throw "Publish failed with exit code $LASTEXITCODE."
}

# Fail loudly if any file the host needs to launch the server is missing,
# rather than shipping a silently incomplete package.
$requiredFiles = @(
    'EtabsMcp.Server.exe',
    'EtabsMcp.Server.dll',
    'EtabsMcp.Server.runtimeconfig.json',
    'EtabsMcp.Server.deps.json'
)

$missingFiles = $requiredFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $publishDirectory $_)) }
if ($missingFiles.Count -gt 0)
{
    throw "Publish output is missing required file(s): $($missingFiles -join ', '). Expected them under $publishDirectory."
}

# ETABSv1.dll is CSI's proprietary interop assembly: it must be resolved at
# runtime from the user's own licensed ETABS installation (see
# EtabsAssemblyResolver), never redistributed inside this package. Fail loudly
# if it reappears here, so a future <Private>true</Private> regression on the
# ETABSv1 reference is caught before a package ships.
if (Test-Path -LiteralPath (Join-Path $publishDirectory 'ETABSv1.dll'))
{
    throw "Publish output must not contain ETABSv1.dll (CSI's proprietary assembly); found it under $publishDirectory. Check <Private> on the ETABSv1 reference in EtabsMcp.Etabs.csproj."
}

# Refuse to ship a package that accidentally bundles secrets, logs, test
# results, or temporary/developer ETABS model files. The server csproj has no
# Content/None items with CopyToOutputDirectory, so `dotnet publish` should
# only ever emit compiled binaries and their runtime dependencies; this is a
# defense-in-depth check against future accidental inclusion, not a
# workaround for a known leak.
$forbiddenPatterns = @('*.log', '*.trx', '*.edb', '*.EDB', '*.ebk', '*.$et', 'audit*.jsonl', '*.pfx', '*.pem', '*.user')
$forbiddenMatches = foreach ($pattern in $forbiddenPatterns)
{
    Get-ChildItem -LiteralPath $publishDirectory -Recurse -Filter $pattern -File -ErrorAction SilentlyContinue
}
if ($forbiddenMatches)
{
    $offendingNames = ($forbiddenMatches | Select-Object -ExpandProperty FullName) -join ', '
    throw "Publish output contains file(s) that must never ship: $offendingNames."
}

$publishedFiles = Get-ChildItem -LiteralPath $publishDirectory -Recurse -File
$totalBytes = ($publishedFiles | Measure-Object -Property Length -Sum).Sum
$totalMb = [math]::Round($totalBytes / 1MB, 2)

Write-Host "Publish verified: $publishDirectory"
Write-Host "Configuration: Release | RID: win-x64 | SelfContained: true | ReadyToRun: $readyToRunArg | NativeAOT: false"
Write-Host ("Total output: {0} files, {1:N0} bytes ({2:N2} MB)" -f $publishedFiles.Count, $totalBytes, $totalMb)
Write-Host "Required launch files present:"
foreach ($file in $requiredFiles)
{
    $item = Get-Item -LiteralPath (Join-Path $publishDirectory $file)
    Write-Host ("  {0,-40} {1,12:N0} bytes   LastWriteTime={2}" -f $item.Name, $item.Length, $item.LastWriteTime)
}
