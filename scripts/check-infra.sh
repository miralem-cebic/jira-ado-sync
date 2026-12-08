#!/usr/bin/env bash
# Compiles the Bicep template and fails on any diagnostic, warnings included. CI (job `infra`) runs this script.
#
#   scripts/check-infra.sh
#
# Needs the Bicep CLI: `bicep` on the PATH, or the copy that `az bicep install` puts into ~/.azure/bin.
set -euo pipefail

cd "$(dirname "$0")/.."

bicep="$(command -v bicep || true)"
if [[ -z "$bicep" && -x "${AZURE_CONFIG_DIR:-$HOME/.azure}/bin/bicep" ]]; then
  bicep="${AZURE_CONFIG_DIR:-$HOME/.azure}/bin/bicep"
fi
if [[ -z "$bicep" ]]; then
  echo "Bicep CLI not found. Install it with 'az bicep install'." >&2
  exit 1
fi

diagnostics="$(mktemp)"
trap 'rm -f "$diagnostics"' EXIT

echo "Compile infra/main.bicep: every diagnostic is an error"
if ! "$bicep" build infra/main.bicep --stdout >/dev/null 2>"$diagnostics" || [[ -s "$diagnostics" ]]; then
  cat "$diagnostics" >&2
  exit 1
fi

echo "Infrastructure template is clean."
