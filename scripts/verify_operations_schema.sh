#!/usr/bin/env bash
# Assert actual Operations SQL tables and migration history on the selected PostgreSQL environment.
set -euo pipefail
: "${DHOLE_ENV_FILE:?}"
: "${COMPOSE_PROJECT:?}"
test -r "$DHOLE_ENV_FILE"
read_key() { grep -m1 "^$1=" "$DHOLE_ENV_FILE" | cut -d= -f2- | tr -d '\r' || true; }
db="$(read_key OPERATIONS_DB)"
db="${db:-dhole_operations}"
user="$(read_key POSTGRES_USER)"
[[ "$db" =~ ^[a-z][a-z0-9_]{0,62}$ ]] || exit 1
test -n "$user"
case "$COMPOSE_PROJECT" in
  dhole) container="postgres";;
  dhole-staging)
    container="$(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging-infra' --filter 'label=com.docker.compose.service=postgres' | head -n1)"
    test -n "$container" || exit 1
    ;;
  *) echo "Unsupported PostgreSQL target" >&2; exit 1;;
esac
sql="SELECT count(*) FROM information_schema.tables WHERE table_schema = 'operations'
AND table_name IN (
'operations_cases','operations_case_sequences','operations_case_stages',
'operations_teams','operations_team_members','operations_assignment_rules',
'operations_stage_assignments','operations_documents','operations_document_versions',
'operations_document_extraction_jobs','outbox_messages','inbox_messages',
'operations_case_quote_links','operations_case_quote_costs','operations_case_milestones',
'operations_case_tasks','operations_case_notes','operations_case_audit_entries');"
count="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "$sql" | tr -d '\r')"
if [[ "$count" != "18" ]]; then
  echo "Operations schema incomplete: found $count of 18 expected tables ($COMPOSE_PROJECT)" >&2
  exit 1
fi
applied="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c \
  'SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '\''202611170310_OperationsFirstTables'\'';' | tr -d '\r')"
test "$applied" = "1" || { echo "Operations first-table migration not recorded" >&2; exit 1; }

schema_applied="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c \
  'SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '\''202611170420_ConfigSchemaAlignment'\'';' | tr -d '\r')"
test "$schema_applied" = "1" || { echo "Config-style schema migration DH-186 not recorded" >&2; exit 1; }
legacy="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c \
  "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_name LIKE 'operations_%';" | tr -d '\r')"
test "$legacy" = "0" || { echo "Legacy public operations tables still present: $legacy" >&2; exit 1; }
contract="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c \
  "SELECT count(*) FROM information_schema.columns WHERE table_schema='operations' AND ((table_name='outbox_messages' AND column_name IN ('event_id','event_type','source_service','payload_json','status','created_at')) OR (table_name='inbox_messages' AND column_name IN ('id','event_id','event_type','source_service','consumer_service','status','created_at','payload_json')));" | tr -d '\r')"
test "$contract" = "14" || { echo "Operations framework messaging contract mismatch" >&2; exit 1; }
road_table="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM information_schema.tables WHERE table_schema='operations' AND table_name='operations_road_document_drafts';" | tr -d '\r')"
test "$road_table" = "1" || { echo "Road document draft table missing" >&2; exit 1; }
road_migration="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c 'SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '\''202612101900_OperationsRoadDocumentDraft'\'';' | tr -d '\r')"
test "$road_migration" = "1" || { echo "Road document migration not recorded" >&2; exit 1; }
echo "Operations schema verified: base tables, road document draft and migration, Config-compatible inbox/outbox ($COMPOSE_PROJECT)"

transit_column="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM information_schema.columns WHERE table_schema='operations' AND table_name='operations_case_stages' AND column_name='transit_tracking_json' AND data_type='jsonb';" | tr -d '\r')"
test "$transit_column" = "1" || { echo "Transit tracking migration missing" >&2; exit 1; }

# Verify the actual running containers, not just the rendered Compose file.
# Never print credentials or the container environment.
expected_workflow="${OPERATIONS_WORKFLOW_2027_ENABLED:-$(read_key OPERATIONS_WORKFLOW_2027_ENABLED)}"
expected_workflow="${expected_workflow:-false}"
case "$expected_workflow" in true|false) ;; *) echo "Invalid Operations workflow feature flag" >&2; exit 1;; esac
if [[ "$COMPOSE_PROJECT" == "dhole-staging" && "$expected_workflow" != "true" ]]; then
  echo "Operations workflow recovery must be enabled in staging" >&2
  exit 1
fi
for service in operations-api operations-workers; do
  mapfile -t ids < <(docker ps -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT" --filter "label=com.docker.compose.service=$service")
  (( ${#ids[@]} > 0 )) || { echo "Missing running $service ($COMPOSE_PROJECT)" >&2; exit 1; }
  for id in "${ids[@]}"; do
    actual="$(docker exec "$id" sh -c 'printf "%s" "${OperationsWorkflow2027__Enabled:-}"')"
    [[ "$actual" == "$expected_workflow" ]] || { echo "$service workflow flag mismatch ($COMPOSE_PROJECT)" >&2; exit 1; }
  done
done
echo "Operations workflow flag verified on API and all workers: $expected_workflow ($COMPOSE_PROJECT)"

# Read-only aggregate evidence for assignment recovery. This is diagnostics,
# not a business mutation or proof that every configured pool is eligible.
if [[ "$COMPOSE_PROJECT" == "dhole-staging" ]]; then
  docker exec "$container" psql -X -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "
    SELECT s.department_code, s.status, count(*) AS unassigned,
      count(*) FILTER (WHERE s.team_id IS NULL) AS without_team,
      count(*) FILTER (WHERE EXISTS (
        SELECT 1 FROM operations.operations_case_audit_entries a
        WHERE a.case_stage_id=s.id AND a.action_code='operations.workflow.stage.queued'
          AND a.actor_user_id IS NOT NULL AND a.actor_user_id <> '00000000-0000-0000-0000-000000000000'
      )) AS queued_for_recovery
    FROM operations.operations_case_stages s
    JOIN operations.operations_cases c ON c.id=s.case_id
    WHERE c.status IN ('ACTIVE','OPEN','APERTURA_VALIDADA')
      AND s.status IN ('PENDING','READY','IN_PROGRESS')
      AND (s.department_code IN ('DOCUMENTACION','FINANZAS','PANAMA','COSTA_RICA') OR s.department_code LIKE 'DESTINO_%')
      AND NOT EXISTS (SELECT 1 FROM operations.operations_stage_assignments x WHERE x.case_stage_id=s.id AND x.released_at_utc IS NULL)
    GROUP BY s.department_code,s.status ORDER BY s.department_code,s.status;"
fi
