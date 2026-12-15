[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DataRoot,
    [Parameter(Mandatory)][string]$EvidenceOutputDirectory,
    [string]$SessionId
)

# Collects one archivable evidence bundle for the mutation/backup/Save-As/
# audit gate: the newest backup file, the newest revisioned Save-As output,
# and the audit.jsonl lines that reference them, copied into a single
# timestamped folder with a manifest tying them together.
#
# This script has not been run in the authoring sandbox (no Windows, no
# ETABS, no real audit log to collect from). Run it on the real machine
# immediately after completing section 5 of manual-acceptance-suite.md.
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\collect-mutation-evidence.ps1 `
#     -DataRoot "C:\ETABS-MCP-Data" `
#     -EvidenceOutputDirectory "C:\ETABS-MCP-Evidence\mutation\2026-07-17" `
#     [-SessionId "session-xxxxxxxx"]

$ErrorActionPreference = 'Stop'

$modelsRoot = Join-Path $DataRoot 'models'
$auditLogPath = Join-Path $DataRoot 'audit.jsonl'

if (-not (Test-Path -LiteralPath $auditLogPath))
{
    throw "Audit log not found at $auditLogPath. Run the mutation workflow (preview/apply/restore/save-as) before collecting evidence."
}

if (-not (Test-Path -LiteralPath $modelsRoot))
{
    throw "Models root not found at $modelsRoot."
}

$backupFiles = Get-ChildItem -LiteralPath $modelsRoot -Recurse -Filter '*.backup-*.edb' -File |
    Sort-Object LastWriteTimeUtc -Descending
$revisionedFiles = Get-ChildItem -LiteralPath $modelsRoot -Recurse -File |
    Where-Object { $_.Name -match '_r\d+\.edb$' } |
    Sort-Object LastWriteTimeUtc -Descending

if ($backupFiles.Count -eq 0)
{
    throw "No .backup-*.edb file found under $modelsRoot. apply_change_set must run (and create a backup) before this evidence can be collected."
}

if ($revisionedFiles.Count -eq 0)
{
    Write-Warning "No _rN.edb revisioned file found under $modelsRoot. This is expected only if no apply_change_set has succeeded yet."
}

$newestBackup = $backupFiles[0]
$newestRevisioned = if ($revisionedFiles.Count -gt 0) { $revisionedFiles[0] } else { $null }

New-Item -ItemType Directory -Path $EvidenceOutputDirectory -Force | Out-Null
Copy-Item -LiteralPath $newestBackup.FullName -Destination $EvidenceOutputDirectory
if ($newestRevisioned)
{
    Copy-Item -LiteralPath $newestRevisioned.FullName -Destination $EvidenceOutputDirectory
}

$auditLines = Get-Content -LiteralPath $auditLogPath
$relevantLines = $auditLines | Where-Object {
    ($SessionId -and $_ -like "*$SessionId*") -or
    ($_ -like "*apply_change_set*") -or
    ($_ -like "*restore_backup*") -or
    ($_ -like "*save_model_as*") -or
    ($_ -like "*preview_change_set*")
}
$auditExcerptPath = Join-Path $EvidenceOutputDirectory 'audit-excerpt.jsonl'
$relevantLines | Set-Content -LiteralPath $auditExcerptPath

$manifest = [ordered]@{
    collected_at_utc      = (Get-Date).ToUniversalTime().ToString('o')
    data_root             = $DataRoot
    session_id_filter     = $SessionId
    backup_file           = $newestBackup.Name
    backup_file_mtime_utc = $newestBackup.LastWriteTimeUtc.ToString('o')
    revisioned_file       = if ($newestRevisioned) { $newestRevisioned.Name } else { $null }
    revisioned_file_mtime_utc = if ($newestRevisioned) { $newestRevisioned.LastWriteTimeUtc.ToString('o') } else { $null }
    audit_excerpt_line_count = $relevantLines.Count
    note                  = 'This bundle links a backup file, a Save-As/apply revisioned output, and the audit.jsonl lines that reference the same mutation operations. It does not itself prove correctness - a human must read audit-excerpt.jsonl and confirm the timestamps/session IDs are consistent with the backup and revisioned file times above.'
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $EvidenceOutputDirectory 'manifest.json')

Write-Host "Evidence bundle written to $EvidenceOutputDirectory"
Write-Host "  backup file:      $($newestBackup.Name)"
Write-Host "  revisioned file:  $(if ($newestRevisioned) { $newestRevisioned.Name } else { '(none found)' })"
Write-Host "  audit lines:      $($relevantLines.Count)"
Write-Host ""
Write-Host "Manually review audit-excerpt.jsonl and manifest.json before treating this as accepted evidence."
