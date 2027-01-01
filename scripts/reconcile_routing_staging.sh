#!/usr/bin/env bash
set -euo pipefail
mode="${1:?diagnose or apply}"
[[ "$mode" == diagnose || "$mode" == apply ]]
release="$(jq -r .releaseId version.json)"
if [[ "$release" == DH-20261231-OPERATIONAL-ROUTING-7483 || "$release" == DH-20261231-OPERATIONAL-ROUTING-MODE-748[567] ]]; then
  exec bash scripts/reconcile_routing_batches.sh "$mode"
fi
[[ "${GITHUB_REF:-}" == refs/heads/develop && "${COMPOSE_PROJECT:-}" == dhole-staging && "${DHOLE_NETWORK:-}" == dhole-staging ]]
[[ "${DHOLE_ENV_FILE##*/}" == .env.staging && -r "$DHOLE_ENV_FILE" ]]
[[ "${GITHUB_SHA:-}" =~ ^[0-9a-f]{40}$ ]]
regional_only=0
case "$release" in
  DH-20261229-OPERATIONS-STAGE-RESOLUTION-74722|DH-20261229-OPERATIONS-INDEPENDENT-STAGES-74723) destination_only=0; regional_only=1 ;;
  DH-20261225-OPERATIONS-P0-RECOVERY-VERIFICATION-73816) destination_only=0 ;;
  DH-20261227-DESTINATION-COMMERCIAL-7467) destination_only=1 ;;
  DH-20261227-OPERATIONS-RECONCILIATION-7468)
    destination_only=1
    target_case=edb8ea1b-0833-45f0-9355-ff3bacca418b ;;
  DH-20261230-OPERATIONS-ROUTE-CORRECTION-74743|DH-20261231-OPERATIONAL-OPENING-P0-74746)
    [[ "$mode" == diagnose ]] || exit 0
    destination_only=0 ;;
  *) exit 0 ;;
esac
mapfile -t workers < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging' --filter 'label=com.docker.compose.service=operations-workers')
[[ "${#workers[@]}" == 1 ]]
test "$(docker inspect --format '{{.Image}}' "${workers[0]}")" =   "$(docker image inspect --format '{{.Id}}' "dhole/operations-workers:staging-${GITHUB_SHA::12}")"

umask 077
output="${RUNNER_TEMP:?}/operations-routing-reconciliation-$GITHUB_RUN_ID-$GITHUB_RUN_ATTEMPT"
mkdir -p -- "$output"
report_directory="${XDG_STATE_HOME:-$HOME/.local/state}/dhole-operations-routing"
mkdir -m 700 -p -- "$report_directory"
command=(docker exec -i -e DHOLE_ROUTING_RECONCILIATION_STAGING=1 -e "DHOLE_ROUTING_DESTINATION_ONLY=$destination_only" -e "DHOLE_ROUTING_REGIONAL_ONLY=$regional_only" "${workers[0]}"
  dotnet /app/Dhole.Operations.Workers.dll --reconcile-routing-staging "$mode")

if [[ "$mode" == diagnose ]]; then
  "${command[@]}" </dev/null > "$output/diagnose.json"
else
  test -s "$output/diagnose.json"
  baseline="$output/diagnose.json"
  if [[ -n "${target_case:-}" ]]; then
    jq -e --arg case "$target_case" '[.[] | select(.caseId == $case)] | select(length == 1)' \
      "$baseline" > "$output/target.json"
    baseline="$output/target.json"
  fi
  "${command[@]}" < "$baseline" > "$output/apply.json"
fi

# Only aggregate data is sent to the workflow log. Per-case evidence stays on the host.
bundle="$(mktemp "$report_directory/.reconciliation.XXXXXXXX")"
trap 'rm -f -- "$bundle"' EXIT
files=(diagnose.json)
if [[ "$mode" == apply ]]; then files+=(apply.json); fi
tar -C "$output" -czf "$bundle" "${files[@]}"
mv -- "$bundle" "$report_directory/$GITHUB_SHA.tar.gz"

DHOLE_DESTINATION_RELEASE="$destination_only" DHOLE_DESTINATION_TARGET="${target_case:-}" python3 - "$output/$mode.json" "$mode" <<'PY'
import json
import os
import sys
from collections import Counter
from pathlib import Path

report = json.loads(Path(sys.argv[1]).read_text())
mode = sys.argv[2]
rows = report if mode == "diagnose" else report["diagnosis"]
assert all(not row["changed"] for row in rows), "El diagnóstico efectuó cambios"
lines = [f"### Recuperación operativa en staging ({mode})", f"Expedientes revisados: {len(rows)}"]
lines += [f"Aperturas {kind}: {count}" for kind, count in sorted(Counter(
    row.get("apertureType") or "SIN_TIPO" for row in rows).items())]
lines.append(f"Expedientes con QUO: {sum(bool(row.get('withQuote')) for row in rows)}")
lines.append(f"Expedientes sin plan persistido: {sum(not row.get('hasPlan') for row in rows)}")
lines += [f"Estado {state}: {count}" for state, count in sorted(Counter(
    row.get("caseStatus") or "SIN_ESTADO" for row in rows).items())]
lines += [f"{result}: {count}" for result, count in sorted(Counter(row["result"] for row in rows).items())]
lines += ["Motivos (por tipo): " + str(dict(sorted(Counter(
    reason.split(":", 1)[0] for row in rows for reason in row["reasons"]).items())))]
if mode == "apply":
    changes = [row for row in report["applied"] if row["changed"]]
    rejected = Counter(reason.split(":", 1)[0] for row in report["applied"] if not row["changed"]
                       for reason in row["reasons"])
    lines.append("Motivos de candidatos conservados: " + str(dict(sorted(rejected.items()))))
    evidence = report["evidence"]
    lines += [f"Candidatos procesados: {len(report['applied'])}", f"Expedientes corregidos: {len(changes)}",
              f"Eventos publicados al comprobar: {sum(row['published'] for row in evidence)}"]
    assert len(evidence) == len(changes) and all(
        row["audit"] and row["outboxCount"] == 1 for row in evidence), "Falta auditoría u outbox único"
    by_case = {row["caseId"]: row for row in rows}
    assert all(
        row["caseId"] in by_case and (
            by_case[row["caseId"]]["version"] != row["version"] or
            by_case[row["caseId"]]["result"] == "CORRECTO" or
            by_case[row["caseId"]]["result"] == "OPERATIVO_INCORRECTO" and not row["after"]["operatorId"]
        ) for row in changes
    ), "La lectura posterior detectó una corrección incompleta"
    if os.environ.get("DHOLE_DESTINATION_RELEASE") == "1":
        target = next((row for row in rows if row["idtra"] == "IDTRA12971"), None)
        assert target is not None, "El expediente informado no existe en staging"
        lines.append("IDTRA12971: " + target["result"] + " " + ", ".join(target["reasons"]))
    if target_case := os.environ["DHOLE_DESTINATION_TARGET"]:
        target = by_case[target_case]
        assert target["result"] == "CORRECTO", f"Destino pendiente: {target['reasons']}"
    by_idtra = {row["idtra"].replace("-", "").upper(): row for row in rows}
    for idtra in ("IDTRA12978", "IDTRA12982", "IDTRA12983"):
        row = by_idtra.get(idtra)
        result = row["result"] if row else "AUSENTE_EN_STAGING"
        reasons = ", ".join(reason.split(":", 1)[0] for reason in row["reasons"]) if row else ""
        lines.append(f"{idtra} (regresión adicional): {result} {reasons}".rstrip())
print("\n".join(lines))
if os.environ.get("GITHUB_STEP_SUMMARY"):
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as summary:
        summary.write("\n\n".join(lines) + "\n")
PY
