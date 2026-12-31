#!/usr/bin/env bash
# Compiles the Bicep files. A misspelt property is only a warning to the compiler, so here every warning counts.
set -euo pipefail
cd "$(dirname "$0")/../infra"

for file in main setup; do
  said=$(bicep build "$file.bicep" --stdout 2>&1 >/dev/null) || true
  [[ -z $said ]] || { echo "$said" >&2; exit 1; }
done

for file in *.bicep; do
  bicep format "$file" --stdout | diff "$file" - >/dev/null || { echo "run: bicep format infra/$file" >&2; exit 1; }
done
echo "ok: $(bicep --version)"
