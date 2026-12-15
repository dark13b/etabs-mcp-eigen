#!/usr/bin/env bash
# Scoped static security rescan for the ETABS MCP server.
#
# Lightweight, repeatable grep-based static check, NOT a replacement for a
# full SAST product. Review the output manually before opening a PR.
#
# Usage:
#   bash tools/security-scan.sh [path-to-repo-root]
#
# Exit code is always 0; this script reports findings, it does not gate a
# build. Review the output manually and record it in a dated rescan
# evidence file under docs/wiki/.

set -uo pipefail

ROOT="${1:-.}"
SRC="$ROOT/src"

if [ ! -d "$SRC" ]; then
  echo "error: $SRC not found (run from repo root or pass repo root as arg 1)" >&2
  exit 1
fi

mapfile -t CS_FILES < <(find "$SRC" -name "*.cs" -not -path "*/bin/*" -not -path "*/obj/*" | sort)

echo "# Scoped security rescan"
echo "Files scanned: ${#CS_FILES[@]}"
echo "Root: $SRC"
echo

section() {
  echo "## $1"
}

run_check() {
  local label="$1"; shift
  section "$label"
  local hits
  hits=$(grep -n "$@" "${CS_FILES[@]}" 2>/dev/null)
  if [ -z "$hits" ]; then
    echo "(no matches)"
  else
    echo "$hits"
  fi
  echo
}

run_check "Process/shell execution" -E "Process\.Start|ProcessStartInfo|cmd\.exe|/bin/sh"
run_check "Hardcoded credential-shaped literals" -iE "password[[:space:]]*=|apikey|api_key|secret[[:space:]]*=[[:space:]]*\""
run_check "Filesystem deletion calls (verify each is allowlist-gated)" -E "Directory\.Delete|File\.Delete"
run_check "Dynamic code loading / reflection invocation" -E "Activator\.CreateInstance|Assembly\.Load|InvokeMember"
run_check "Direct stdout writes (stdio MCP framing risk)" "Console.Write"
run_check "Blanket exception swallowing" -E "catch[[:space:]]*\([[:space:]]*Exception[[:space:]]*\)|catch[[:space:]]*\{[[:space:]]*\}"
run_check "unsafe code blocks" -E "\bunsafe\b"
run_check "Non-cryptographic RNG usage (verify not used for tokens)" "new Random("
run_check "Outstanding TODO/FIXME/HACK markers" -E "TODO|FIXME|HACK"
run_check "String-built file paths outside PathAllowlist (manual review required)" -E "Path\.Combine\(.*(DataRoot|AllowlistedRoot)"

echo "## Notes"
echo "- This script only performs textual pattern matching; it cannot prove the"
echo "  absence of a vulnerability class, only flag candidates for manual review."
echo "- It does not cover: dependency/NuGet CVE scanning, secrets-in-git-history"
echo "  scanning, COM interop marshalling correctness, or ETABS OAPI misuse."
echo "  Those require a real SAST/dependency-audit tool and manual API review."
