#!/usr/bin/env bash
# Writes the software bill of materials (SBOM) of the Function as CycloneDX JSON (baseline rule SEC-002). The release
# workflow attaches it to the GitHub release; CI runs it on every change, so a release is never the first run.
#
#   scripts/sbom.sh VERSION OUTPUT
#
# VERSION is the released version without the leading "v", OUTPUT the JSON file to write. Needs the .NET SDK from
# global.json and jq. The tool, CycloneDX, is pinned in .config/dotnet-tools.json (docs/dependencies.md).
set -euo pipefail

if [ "$#" -ne 2 ]; then
  echo "Usage: scripts/sbom.sh VERSION OUTPUT" >&2
  exit 2
fi
version="$1"
case "$2" in
  /*) output="$2" ;;
  *) output="$PWD/$2" ;;
esac

cd "$(dirname "$0")/.."
# The deployable project: its restore holds the whole closure, the packages of the referenced projects included.
# Test projects and scripts do not ship, so they are not in the SBOM.
project=src/JiraAdoSync.Functions/JiraAdoSync.Functions.csproj

echo "Restore the Function as it ships, from the lock files"
dotnet restore "$project" --locked-mode -p:Configuration=Release

echo "Restore the SBOM tool"
dotnet tool restore

echo "Write the SBOM"
mkdir -p "$(dirname "$output")"
# Analyzers and the Functions SDK stay in the SBOM with scope "excluded": they are used at build time only.
dotnet tool run dotnet-CycloneDX "$project" \
  --disable-package-restore \
  --output-format Json \
  --set-name jira-ado-sync \
  --set-version "$version" \
  --output "$(dirname "$output")" \
  --filename "$(basename "$output")"

# A bill of materials without components means the tool read nothing. That must not reach a release.
count="$(jq '[.components[]? | select(.scope != "excluded")] | length' "$output")"
if [ "$count" -eq 0 ]; then
  echo "::error::The SBOM in $output lists no runtime components."
  exit 1
fi
echo "SBOM written to $output: $count runtime components."
