#!/usr/bin/env bash
# Verify effective configuration inside the deployed API; never print file data or secrets.
set -euo pipefail
[[ $# == 1 && -n "$1" ]] || { echo "Usage: $0 API_CONTAINER_ID" >&2; exit 2; }
docker exec -i "$1" sh -s <<'CHECK'
set -eu
failed=0
fail() { printf '%s\n' "::error::Road preview: $1" >&2; failed=1; }
enabled() { [ "$(printf '%s' "$1" | tr '[:upper:]' '[:lower:]')" = true ]; }
enabled "${OperationsDocuments__Enabled:-}" || fail "documents feature disabled"
enabled "${OperationsDocuments__RoadPreview__ReviewedOriginals:-}" || fail "original templates have not been reviewed/enabled"
enabled "${OperationsDocuments__RoadPreview__ReviewedPdfLayout:-}" || fail "PDF layout has not been reviewed/enabled"
check_template() {
  label=$1; path=$2; expected=$3
  if [ -z "$path" ] || [ ! -f "$path" ] || [ ! -r "$path" ]; then
    fail "$label template missing or unreadable"; return
  fi
  actual=$(sha256sum "$path" | cut -d' ' -f1)
  [ "$actual" = "$expected" ] || fail "$label template fingerprint mismatch"
}
check_template "Carta porte" "${OperationsDocuments__RoadPreview__CartaPortePath:-}" "efaa58d4489df2c82af8d45be5be9febc74757ea2d90ea83e15a0030cd23cf51"
check_template "Manifest" "${OperationsDocuments__RoadPreview__ManifestPath:-}" "be0af6d14bbb9053817f7a8db79ad7985b829bf5799b2f36c7e934bd5fab39d9"
if ! /usr/bin/libreoffice --version >/dev/null 2>&1; then fail "PDF converter unavailable"; fi
[ "$failed" -eq 0 ] || exit 1
echo "PASS road preview runtime prerequisites (not an authenticated download test)"
CHECK
