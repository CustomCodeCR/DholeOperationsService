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
check_template() {
  label=$1; path=$2; expected=$3
  if [ -z "$path" ] || [ ! -f "$path" ] || [ ! -r "$path" ]; then
    fail "$label template missing or unreadable"; return
  fi
  actual=$(sha256sum "$path" | cut -d' ' -f1)
  [ "$actual" = "$expected" ] || fail "$label template fingerprint mismatch"
}
check_template "Carta porte" "/app/Templates/Road/carta-porte.docx" "5af929c976ad3c236d819dcfbbb07cc1e4aa6c28d52950a5509e3d670c4a5a90"
check_template "Manifest" "/app/Templates/Road/manifiesto.docx" "6ce6d5cc7aae002fdbdcef3164f4b062241eeb12265fd8e55b47502cc9b1104f"
if ! /usr/bin/libreoffice --version >/dev/null 2>&1; then fail "PDF converter unavailable"; fi
# Office family substitutes must not collapse to generic Liberation Sans.
fc-match -f '%{family}\n' Calibri | grep -Eiq '^(Calibri|Carlito)(,|$)' || fail "Calibri-compatible font unavailable"
fc-match -f '%{family}\n' Cambria | grep -Eiq '^(Cambria|Caladea)(,|$)' || fail "Cambria-compatible font unavailable"
[ "$failed" -eq 0 ] || exit 1
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
for name in carta-porte manifiesto; do
  timeout 30s /usr/bin/libreoffice "-env:UserInstallation=file://$work/profile" --headless --convert-to pdf:writer_pdf_Export --outdir "$work" "/app/Templates/Road/$name.docx" >/dev/null 2>&1 || fail "$name PDF conversion failed"
  if [ ! -s "$work/$name.pdf" ] || [ "$(head -c 5 "$work/$name.pdf")" != '%PDF-' ]; then fail "$name invalid PDF"; fi
done
[ "$failed" -eq 0 ] || exit 1
echo "PASS road preview runtime prerequisites (not an authenticated download test)"
CHECK
