#!/usr/bin/env bash
# Minimal, dependency-free secret scan over tracked files (keys, tokens, private keys, connection strings).
set -euo pipefail
cd "$(dirname "$0")/.."
patterns=(
  'AKIA[0-9A-Z]{16}'
  'gh[pousr]_[A-Za-z0-9]{36,}'
  'github_pat_[A-Za-z0-9_]{40,}'
  'xox[baprs]-[A-Za-z0-9-]{10,}'
  'sk-[A-Za-z0-9]{32,}'
  'sk-ant-[A-Za-z0-9_-]{20,}'
  'AIza[0-9A-Za-z_-]{35}'
  '-----BEGIN (RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----'
  '(?i)(password|passwd|pwd|secret|apikey|api_key)\s*[=:]\s*["'"'"'][^"'"'"' ]{8,}["'"'"']'
  '(?i)AccountKey=[A-Za-z0-9+/=]{20,}'
)
found=0
files=$(git ls-files | grep -vE '^ci/secret-scan.sh$|packages.lock.json$|\.(png|ico|bmp|jpg)$' || true)
for pat in "${patterns[@]}"; do
  if hits=$(echo "$files" | xargs -r grep -nP -- "$pat" 2>/dev/null); then
    echo "Possible secret ($pat):"; echo "$hits"; found=1
  fi
done
if [ $found -eq 0 ]; then echo "Secret scan: nessun segreto trovato."; fi
exit $found
