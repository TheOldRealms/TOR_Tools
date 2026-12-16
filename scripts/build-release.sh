#!/usr/bin/env bash
# Builds the self-contained release bundles from scratch:
#
#   release/            Windows GUI   (TORTools.App,      win-x64)
#   release-mcp/        Windows MCP   (TORTools.Mcp.Host, win-x64)
#   release-linux/      Linux GUI     (TORTools.App,      linux-x64)
#   release-linux-mcp/  Linux MCP     (TORTools.Mcp.Host, linux-x64)
#
# Usage: scripts/build-release.sh [bundle...]
#   With no arguments all four are built; otherwise name the folders to build,
#   e.g. scripts/build-release.sh release-linux release-linux-mcp
#
# Runs from Git Bash on Windows or any shell on Linux. Requires the .NET SDK;
# no native toolchain is needed, every native library comes from NuGet.
# Schemas are copied into each bundle by the projects' <Content> items.
set -euo pipefail

cd "$(dirname "$0")/.."

ALL=(release release-mcp release-linux release-linux-mcp)
if [ $# -gt 0 ]; then BUNDLES=("$@"); else BUNDLES=("${ALL[@]}"); fi

APP=src/TORTools.App/TORTools.App.csproj
MCP=src/TORTools.Mcp.Host/TORTools.Mcp.Host.csproj

for bundle in "${BUNDLES[@]}"; do
  case "$bundle" in
    release)           proj=$APP; rid=win-x64 ;;
    release-mcp)       proj=$MCP; rid=win-x64 ;;
    release-linux)     proj=$APP; rid=linux-x64 ;;
    release-linux-mcp) proj=$MCP; rid=linux-x64 ;;
    *) echo "build-release: unknown bundle '$bundle' (expected one of: ${ALL[*]})" >&2; exit 2 ;;
  esac

  echo "==> $bundle ($rid)"
  # Start clean so files dropped from the build don't linger in the bundle.
  rm -rf "$bundle"
  # The two -p flags make the output depend only on the code: no git commit id
  # baked into the version (it would always be the previous commit, since the
  # hook builds before the commit exists) and no local folder paths in the
  # .pdb files, so every machine produces byte-identical bundles.
  dotnet publish "$proj" -c Release -r "$rid" --self-contained true \
    -p:IncludeSourceRevisionInInformationalVersion=false \
    -p:ContinuousIntegrationBuild=true \
    -o "$bundle" -nologo -v quiet
done

echo "==> done: ${BUNDLES[*]}"
