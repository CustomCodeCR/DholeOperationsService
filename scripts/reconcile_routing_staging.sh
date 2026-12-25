#!/usr/bin/env bash
set -euo pipefail
[[ "${GITHUB_REF:-}" == refs/heads/develop && "${COMPOSE_PROJECT:-}" == dhole-staging && "${DHOLE_NETWORK:-}" == dhole-staging ]]
[[ "${DHOLE_ENV_FILE##*/}" == .env.staging && -r "$DHOLE_ENV_FILE" ]]
if ! python3 -c 'import json,sys; sys.exit(json.load(open("version.json"))["releaseId"] != "DH-20261225-OPERATIONS-ROUTING-RECONCILIATION-7387")'; then
  exit 0
fi
[[ "${OPERATIONS_ROUTING_QA_CASE_ID:-}" =~ ^[0-9a-fA-F-]{36}$ ]]
mapfile -t workers < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging' --filter 'label=com.docker.compose.service=operations-workers')
[[ "${#workers[@]}" == 1 ]]
output="${RUNNER_TEMP:?}/operations-routing-reconciliation"
umask 077
mkdir -p -- "$output"
[[ "${GITHUB_SHA:-}" =~ ^[0-9a-f]{40}$ ]]
report_directory="${XDG_STATE_HOME:-$HOME/.local/state}/dhole-operations-routing"
mkdir -m 700 -p -- "$report_directory"

docker exec -e DHOLE_ROUTING_RECONCILIATION_STAGING=1 "${workers[0]}" \
  dotnet /app/Dhole.Operations.Workers.dll --reconcile-routing-staging "$OPERATIONS_ROUTING_QA_CASE_ID" > "$output/evidence.json"

python3 - "$output" <<'PY'
import csv
import json
import os
import sys
from collections import Counter
from pathlib import Path

output = Path(sys.argv[1])
report = json.loads((output / "evidence.json").read_text())
results = {row["caseId"]: row for row in report["verification"]}
with (output / "matriz.tsv").open("w", newline="") as target:
    writer = csv.writer(target, delimiter="\t")
    writer.writerow(["IDTRA", "Departamento anterior", "Equipo anterior", "Operativo anterior",
                     "Departamento calculado", "Equipo calculado", "Operativo nuevo",
                     "Diagnóstico inicial", "Resultado verificado", "Motivos", "Corregido"])
    for row in report["initial"]:
        final = results.get(row["caseId"])
        writer.writerow([row["idtra"], row["before"]["department"], row["before"]["team"], row["before"]["operatorId"],
                         row["expected"]["department"], row["expected"]["team"], final["after"]["operatorId"] if final else None,
                         row["finding"], final["result"] if final else "ESTADO_CAMBIO_DURANTE_LA_VERIFICACION",
                         "; ".join(final["reasons"]) if final else "", row["changed"]])
counts = Counter(row["result"] for row in report["verification"])
print("Expedientes verificados", len(results), dict(counts))
print("Expedientes modificados", sum(row["changed"] for row in report["initial"]))
print("Segunda ejecución idempotente", report["idempotent"])
print("Auditorías persistidas", sum(row["audit"] for row in report["evidence"]))
print("Eventos publicados", sum(row["streamPublished"] for row in report["evidence"]))
if os.environ.get("GITHUB_STEP_SUMMARY"):
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as summary:
        summary.write("### Conciliación de rutas en staging\n\n")
        summary.write(f"- Expedientes verificados: {len(results)}\n")
        for result, count in sorted(counts.items()):
            summary.write(f"- {result}: {count}\n")
        summary.write(f"- Segunda ejecución idempotente: {report['idempotent']}\n")
PY
bundle="$(mktemp "$report_directory/.reconciliation.XXXXXXXX")"
trap 'rm -f -- "$bundle"' EXIT
tar -C "$output" -czf "$bundle" evidence.json matriz.tsv
mv -- "$bundle" "$report_directory/$GITHUB_SHA.tar.gz"

python3 - "$output/evidence.json" <<'PY'
import json
import sys

with open(sys.argv[1]) as source:
    report = json.load(source)
assert report["idempotent"], "La segunda ejecución efectuó cambios"
assert all(row["audit"] and row["outboxCount"] == 1 for row in report["evidence"]), "Falta auditoría u outbox único"
PY
