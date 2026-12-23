#!/usr/bin/env bash
# Runs every test project that does not need Windows. Usable locally and in CI.
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p artifacts/test-results
for p in tests/Titan.Core.Tests tests/Titan.Presentation.Tests tests/Titan.Audit.Core.Tests; do
  [ -d "$p" ] || continue
  name=$(basename "$p")
  dotnet test "$p" -c Release --logger "trx;LogFileName=$name.trx" --results-directory artifacts/test-results
done
