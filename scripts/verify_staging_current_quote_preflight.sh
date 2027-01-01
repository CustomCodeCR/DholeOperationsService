#!/usr/bin/env bash
# Staging-only. No migrations, schema writes, backfills, flag changes or data repair.
set -euo pipefail
[[ "${COMPOSE_PROJECT:-}" == dhole-staging && "${DHOLE_NETWORK:-}" == dhole-staging ]]
[[ "${GITHUB_REF:-}" == refs/heads/develop ||
    ( "${GITHUB_EVENT_NAME:-}" == workflow_dispatch && "${GITHUB_REF:-}" == refs/heads/fix/operational-routing-13153 &&
      "${GITHUB_REPOSITORY:-}" == CustomCodeCR/DholeOperationsService &&
      "$(jq -r .releaseId version.json)" == DH-20261231-OPERATIONAL-ROUTING-7483 ) ]]
[[ "${DHOLE_ENV_FILE##*/}" == .env.staging && -r "$DHOLE_ENV_FILE" ]]
read_key() { grep -m1 "^$1=" "$DHOLE_ENV_FILE" | cut -d= -f2- | tr -d '\r' || true; }
db="$(read_key OPERATIONS_DB)"
db="${db:-dhole_operations}"
user="$(read_key POSTGRES_USER)"
[[ "$db" =~ ^[a-z][a-z0-9_]{0,62}$ && -n "$user" ]]
mapfile -t pg < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging-infra' --filter 'label=com.docker.compose.service=postgres')
[[ "${#pg[@]}" == 1 ]]
psql=(docker exec -i -e 'PGOPTIONS=-c default_transaction_read_only=on -c statement_timeout=30000' "${pg[0]}" psql -X -w -At -v ON_ERROR_STOP=1 -U "$user" -d "$db")
# Fail closed before startup's EF migration could apply a pending migration.
applied="$("${psql[@]}" -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory"')"
mapfile -t expected < <(grep -rhoE '\[Migration\("[^"]+"\)\]' src/Dhole.Operations.Persistence/Migrations | sed -E 's/.*"([^"]+)".*/\1/' | sort -u)
[[ "${#expected[@]}" -gt 10 ]]
for migration in "${expected[@]}"; do
  if ! grep -Fxq "$migration" <<< "$applied"; then
    case "$migration" in
      202612220020_OperationsItineraryHubConsolidation|202612230100_OperationsConsolidationTransport|202612242300_OperationsCaseUrgency|202612242310_OperationsFinancialStatus|202612242320_OperationsManagementValidation|202612249901_OperationsRoutingExecution|202612250100_OperationsRoutingStageIdentity|202612312350_OperationsDocumentSequence|202612312355_OperationsDocumentStageSequence)
        echo "Approved additive schema pending: $migration."
        ;;
      202612271900_OperationsRecoverAutomaticCommercialRequests)
        echo "Approved commercial recovery outbox migration pending: $migration."
        ;;
      202612282100_OperationsReviewRequester)
        echo "Approved requester snapshot and outbox migration pending: $migration."
        ;;
      *)
        echo "::error::Unexpected pending Operations migration: $migration; refusing deployment."
        exit 1
        ;;
    esac
  fi
done
echo "Existing migrations verified; only explicitly approved additive migrations may remain pending. No preflight writes executed."
# Preserve staging's current read switches exactly; never enable new switches.
mapfile -t api < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging' --filter 'label=com.docker.compose.service=operations-api')
[[ "${#api[@]}" == 1 ]]
docker inspect --format '{{json .Config.Env}}' "${api[0]}" | python3 -c '
import json, os, re, sys
env = dict(x.split("=", 1) for x in json.load(sys.stdin) if "=" in x)
for area in ("Cargo","Opening","Transit","Destination","Itinerary","RoadDraft","HouseBill","Review","ManualDraft"):
    val = env.get("OperationsRelational__"+area+"ReadEnabled","false").lower()
    if val not in ("true","false"): raise SystemExit("Unexpected existing read switch")
    key=re.sub(r"(?<!^)(?=[A-Z])","_",area).upper()
    with open(os.environ["GITHUB_ENV"],"a",encoding="utf-8") as f: f.write("OPERATIONS_RELATIONAL_"+key+"_READ="+val+"\n")
print("Existing staging read switches preserved; no architecture activation.")
'
"${psql[@]}" < scripts/diagnose_current_quotes_7275.sql
# P0 Air-LCL diagnostics on the real staging schema (read-only).
"${psql[@]}" < scripts/diagnose_air_lcl_opening_7292.sql

"${psql[@]}" < scripts/diagnose_air_recovery_7294.sql
