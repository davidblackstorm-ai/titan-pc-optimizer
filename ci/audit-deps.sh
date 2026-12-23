#!/usr/bin/env bash
# Fails if any NuGet dependency (direct or transitive) has a known vulnerability.
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p artifacts
fail=0
for p in src/Titan.Core tests/Titan.Core.Tests src/Titan.Presentation tests/Titan.Presentation.Tests; do
  [ -d "$p" ] || continue
  out=$(dotnet list "$p" package --vulnerable --include-transitive 2>&1 || true)
  echo "$out" | tee -a artifacts/dependency-audit.txt
  if echo "$out" | grep -qiE "has the following vulnerable packages"; then fail=1; fi
done
exit $fail
