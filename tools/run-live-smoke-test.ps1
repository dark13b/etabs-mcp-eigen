[CmdletBinding()]
param(
    [switch]$ConfirmDisposableRun,
    [string]$ServerExe = (Join-Path $PSScriptRoot '..\src\EtabsMcp.Server\bin\Release\net10.0\EtabsMcp.Server.exe')
)

# Disposable Live ETABS Smoke Test preflight & runner.
# Refuses to launch ETABS unless -ConfirmDisposableRun is explicitly passed.

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$commitSha = (git -C $repoRoot rev-parse HEAD 2>$null)
if (-not $commitSha) { $commitSha = "UNCOMMITTED" }

Write-Host "=== ETABS MCP Live Smoke Test Preflight ==="
Write-Host "Candidate Commit : $commitSha"
Write-Host "Server Binary    : $ServerExe"

$runningEtabs = @(Get-Process -Name "ETABS" -ErrorAction SilentlyContinue)
Write-Host "Running ETABS    : $($runningEtabs.Count) instance(s)"

if ($runningEtabs.Count -gt 0) {
    Write-Warning "Existing ETABS process(es) detected (PIDs: $($runningEtabs.Id -join ', ')). Close or isolate before running live smoke tests."
}

if (-not $ConfirmDisposableRun) {
    Write-Host ""
    Write-Host "[PREFLIGHT ONLY] Pass -ConfirmDisposableRun to execute the disposable live smoke test." -ForegroundColor Yellow
    Write-Host "See docs/LIVE_SMOKE_TEST.md for the 7-step verification checklist."
    return
}

if (-not (Test-Path -LiteralPath $ServerExe)) {
    throw "Server binary not found at '$ServerExe'. Build Release first: dotnet build EtabsMcp.sln -c Release"
}

$filter = "Category=RequiresEtabs&(FullyQualifiedName~Official_client_completes_server_owned_start_status_close_lifecycle|FullyQualifiedName~Official_client_builds_analyzes_and_verifies_G1_through_MCP)"
Write-Host "Running disposable live ETABS smoke tests with filter:"
Write-Host "  $filter"

$output = dotnet test (Join-Path $repoRoot 'tests\EtabsMcp.IntegrationTests\EtabsMcp.IntegrationTests.csproj') `
    --configuration Release `
    --filter $filter `
    --verbosity normal 2>&1

$output | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) {
    throw "Live smoke test failed with exit code $LASTEXITCODE."
}
if (($output -join "`n") -match 'No test matches the given testcase filter|Total tests:\s*0') {
    throw "Live smoke test matched 0 tests; refusing false pass."
}
