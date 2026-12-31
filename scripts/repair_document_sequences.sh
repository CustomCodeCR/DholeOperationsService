#!/usr/bin/env bash
set -euo pipefail

case "${1:---dry-run}" in
    --dry-run) apply=false ;;
    --apply) apply=true ;;
    *) echo 'Uso: repair_document_sequences.sh [--dry-run|--apply] (conexión mediante variables PG*)' >&2; exit 2 ;;
esac
[ "$#" -le 1 ] || exit 2
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
catalog="$(cat "$root/src/Dhole.Operations.Domain/Services/OperationsDocumentCatalog.json")"
psql -X -v "apply=$apply" -v "catalog=$catalog" -f "$root/scripts/repair_document_sequences.sql"
