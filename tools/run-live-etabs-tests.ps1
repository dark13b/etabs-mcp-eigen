[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('SelfHosted', 'Attach', 'All')]
    [string]$Mode,

    # Only used by -Mode All while waiting, between the SelfHosted and Attach
    # groups, for the developer to manually start a user-owned ETABS instance.
    # This script never starts ETABS itself for the Attach group.
    [int]$AttachWaitTimeoutSeconds = 300,
    [int]$AttachPollIntervalSeconds = 5
)

# Runs the live-ETABS integration test groups deterministically and never
# concurrently. ETABS cannot safely serve two callers at once (see
# docs/wiki/development-log.md, 2026-07-12: "Serialized the integration-test
# assembly after parallel attaches caused an ETABS RPC failure"), and the two
# live groups make mutually exclusive assumptions about whether ETABS is
# already running, so mixing them in one `dotnet test` invocation is
# nondeterministic:
#
#   SelfHosted (Category=RequiresEtabs&Environment=SelfHostedEtabs)
#     Tests that start, own, and close their own ETABS instance
#     (GoldenCantileverIntegrationTests, GoldenSimplySupportedBeamIntegrationTests
#     [G2], McpG3StackedCantileverIntegrationTests [G3], and the McpStdio
#     server-owned start/status/close and G1 lifecycle tests). Requires that
#     NO ETABS process is already running before the group starts.
#
#   Attach (Environment=RequiresRunningEtabs)
#     Tests that call attach_to_etabs / EtabsGateway.AttachAsync and expect a
#     user-owned ETABS instance to already be open (EtabsGatewayIntegrationTests,
#     and the McpStdio attach/poll/read tests). Requires that AT LEAST ONE
#     ETABS process is already running before the group starts. This script
#     never starts or force-closes that instance; it is the developer's.
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\run-live-etabs-tests.ps1 -Mode SelfHosted
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\run-live-etabs-tests.ps1 -Mode Attach
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\run-live-etabs-tests.ps1 -Mode All
#
# Exit code is 0 only if every group that ran succeeded. Any group failure,
# or a precondition violation (wrong ETABS process state), produces a
# non-zero exit code.

$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$integrationTestProject = Join-Path $repositoryRoot 'tests\EtabsMcp.IntegrationTests\EtabsMcp.IntegrationTests.csproj'
$testResultsDirectory = Join-Path $repositoryRoot 'tests\EtabsMcp.IntegrationTests\TestResults'
$runStamp = Get-Date -Format 'yyyyMMdd-HHmmss'

if (-not (Test-Path -LiteralPath $integrationTestProject))
{
    throw "Integration test project not found: $integrationTestProject"
}

function Get-EtabsProcessCount
{
    @(Get-Process -Name 'ETABS' -ErrorAction SilentlyContinue).Count
}

function Invoke-FilteredLiveTestRun
{
    param(
        [Parameter(Mandatory)][string]$GroupName,
        [Parameter(Mandatory)][string]$Filter
    )

    New-Item -ItemType Directory -Path $testResultsDirectory -Force | Out-Null
    $trxName = "live-etabs-$GroupName-$runStamp.trx"
    $trxPath = Join-Path $testResultsDirectory $trxName

    Write-Host ""
    Write-Host "--- Running $GroupName live-ETABS group ---"
    Write-Host "Filter:  $Filter"
    Write-Host "TRX out: $trxPath"

    # IMPORTANT: capture dotnet's console output into a variable instead of letting
    # it fall through uncaptured. When an external process's stdout lines are not
    # captured, PowerShell still treats them as objects written to this function's
    # success output stream. With nothing assigning/consuming that stream, the
    # caller's `$exitCode = Invoke-FilteredLiveTestRun ...` ends up receiving an
    # array of [ ...dotnet console output strings..., $exitCode ] instead of a lone
    # integer. Comparisons like `$exitCode -ne 0` then run PowerShell's array
    # -ne filter (which returns the non-matching elements, i.e. every text line)
    # instead of a scalar comparison, so the `if` block sees a non-empty/truthy
    # array even when the real exit code is 0 -- a false failure. Capturing the
    # output here and returning only the integer exit code avoids that.
    $testOutput = & dotnet test $integrationTestProject `
        --configuration Release `
        --filter $Filter `
        --logger "trx;LogFileName=$trxName" `
        --results-directory $testResultsDirectory 2>&1

    $exitCode = [int]$LASTEXITCODE

    $testOutput | ForEach-Object {
        Write-Host $_
    }

    if ($exitCode -eq 0)
    {
        Write-Host "$GroupName group PASSED (exit code 0). TRX: $trxPath"
    }
    else
    {
        Write-Host "$GroupName group FAILED (exit code $exitCode). TRX: $trxPath"
    }

    return [int]$exitCode
}

function Invoke-SelfHostedGroup
{
    $existing = Get-EtabsProcessCount
    if ($existing -gt 0)
    {
        throw ("SelfHosted mode requires that no ETABS process is already running: these tests " +
            "start, own, and close their own ETABS instance, and a pre-existing instance would " +
            "corrupt their process-count and close-safety assertions. Found $existing running " +
            "ETABS process(es). Close every ETABS instance and re-run. This script will not close " +
            "them for you.")
    }
    Write-Host "Precondition confirmed: 0 ETABS processes running. Starting SelfHosted group."

    $exitCode = Invoke-FilteredLiveTestRun -GroupName 'selfhosted' -Filter 'Category=RequiresEtabs&Environment=SelfHostedEtabs'

    $remaining = Get-EtabsProcessCount
    if ($remaining -gt 0)
    {
        Write-Warning ("$remaining ETABS process(es) remained running after the SelfHosted group " +
            "finished. Every SelfHosted test is expected to close the instance it started (via " +
            "prepare_close_etabs -> confirmation_token -> close_etabs, or ApplicationExit for the " +
            "raw-COM golden models). This indicates a teardown failure and must be investigated " +
            "before trusting Attach-mode results run immediately afterward. This script will not " +
            "force-close the leftover process(es).")
    }
    else
    {
        Write-Host "Post-condition confirmed: 0 test-owned ETABS processes remain."
    }

    return [PSCustomObject]@{ ExitCode = $exitCode; RemainingEtabsProcesses = $remaining }
}

function Invoke-AttachGroup
{
    $running = Get-EtabsProcessCount
    if ($running -eq 0)
    {
        throw ("Attach mode requires at least one already-running, user-owned ETABS instance: " +
            "these tests call attach_to_etabs / EtabsGateway.AttachAsync and expect ETABS to " +
            "already be open. Start ETABS manually, then re-run. This script will not start " +
            "ETABS for you in Attach mode.")
    }
    Write-Host "Precondition confirmed: $running ETABS process(es) running. Starting Attach group."

    return Invoke-FilteredLiveTestRun -GroupName 'attach' -Filter 'Environment=RequiresRunningEtabs'
}

function Wait-ForUserOwnedEtabsInstance
{
    param(
        [Parameter(Mandatory)][int]$TimeoutSeconds,
        [Parameter(Mandatory)][int]$PollIntervalSeconds
    )

    if ((Get-EtabsProcessCount) -gt 0)
    {
        return
    }

    Write-Host ""
    Write-Host "=== Manual step required ==="
    Write-Host "The SelfHosted group finished and closed its own ETABS instance."
    Write-Host "Please start ETABS now by hand (open the application normally) so the Attach"
    Write-Host "group can attach to a user-owned instance. This script does not start ETABS"
    Write-Host "for you in Attach mode -- it only waits and detects it, up to $TimeoutSeconds seconds."

    $elapsed = 0
    while ($elapsed -lt $TimeoutSeconds)
    {
        Start-Sleep -Seconds $PollIntervalSeconds
        $elapsed += $PollIntervalSeconds
        if ((Get-EtabsProcessCount) -gt 0)
        {
            Write-Host "Detected a running ETABS process after $elapsed second(s). Continuing."
            return
        }
        Write-Host "Still waiting for ETABS to start... ($elapsed/$TimeoutSeconds seconds elapsed)"
    }

    throw ("Timed out after $TimeoutSeconds seconds waiting for a user-owned ETABS instance to " +
        "start. Start ETABS manually and re-run with -Mode Attach once it is open.")
}

switch ($Mode)
{
    'SelfHosted'
    {
        $result = Invoke-SelfHostedGroup

        # A leaked ETABS process is a failure of the group, not a warning. Every
        # SelfHosted test owns the instance it starts and must close it; a process
        # still running here means a teardown path did not execute, which would also
        # poison any Attach-mode run that followed. Since the group refuses to start
        # unless zero ETABS processes are running, a non-zero count now is
        # unambiguously test-owned.
        if ([int]$result.ExitCode -ne 0 -or [int]$result.RemainingEtabsProcesses -gt 0)
        {
            if ([int]$result.ExitCode -eq 0)
            {
                Write-Host ("SelfHosted group FAILED: all tests passed but " +
                    "$($result.RemainingEtabsProcesses) ETABS process(es) leaked. Close them " +
                    "manually and investigate the teardown path before re-running.")
            }

            exit 1
        }

        exit 0
    }
    'Attach'
    {
        $exitCode = Invoke-AttachGroup
        exit $exitCode
    }
    'All'
    {
        Write-Host "=== Live ETABS test run: All (SelfHosted then Attach, never concurrently) ==="

        $selfHostedResult = Invoke-SelfHostedGroup
        if ($selfHostedResult.RemainingEtabsProcesses -gt 0)
        {
            throw ("Refusing to proceed to the Attach group: $($selfHostedResult.RemainingEtabsProcesses) " +
                "ETABS process(es) leaked from the SelfHosted group. Since SelfHosted mode requires zero " +
                "ETABS processes at the start, any process still running now is a leaked test-owned " +
                "instance, not the developer's -- attaching to it would be unsafe and could be mistaken " +
                "for a real user-owned instance. Close it manually, investigate the teardown failure, " +
                "and re-run.")
        }

        Wait-ForUserOwnedEtabsInstance -TimeoutSeconds $AttachWaitTimeoutSeconds -PollIntervalSeconds $AttachPollIntervalSeconds

        $attachExitCode = Invoke-AttachGroup

        Write-Host ""
        Write-Host "=== Summary ==="
        Write-Host "SelfHosted exit code: $($selfHostedResult.ExitCode)"
        Write-Host "Attach exit code:     $attachExitCode"

        if ($selfHostedResult.ExitCode -ne 0 -or $attachExitCode -ne 0)
        {
            Write-Host "One or more live-ETABS groups FAILED."
            exit 1
        }

        Write-Host "Both live-ETABS groups PASSED."
        exit 0
    }
}
