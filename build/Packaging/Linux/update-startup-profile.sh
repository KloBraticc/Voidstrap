#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
PROGRAM="${1:?A published Linux program is required}"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/voidstrap-profile.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

echo "Open every page, then close Voidstrap"
DOTNET_ReadyToRun=0 \
DOTNET_TieredPGO=0 \
DOTNET_JitDisasmSummary=1 \
DOTNET_JitStdOutFile="$WORK/methods.txt" \
DOTNET_BUNDLE_EXTRACT_BASE_DIR="$WORK/program" \
  "$PROGRAM" -settings

LIBRARY="$(find "$WORK/program" -name Voidstrap.dll -print -quit)"
dotnet run --project "$ROOT/build/Packaging/Linux/StartupProfile" --artifacts-path "$WORK/tool" -- \
  "$(dirname "$LIBRARY")" "$ROOT/src/Voidstrap.Cross/LinuxStartup.mibc" "$WORK/methods.txt"
