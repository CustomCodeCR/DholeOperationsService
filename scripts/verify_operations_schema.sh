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
'operations_document_extraction_jobs','operations_document_case_links','outbox_messages','inbox_messages',
'operations_case_quote_links','operations_case_quote_costs','operations_case_milestones',
'operations_case_tasks','operations_case_notes','operations_case_audit_entries');"
count="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "$sql" | tr -d '\r')"
if [[ "$count" != "19" ]]; then
  echo "Operations schema incomplete: found $count of 19 expected tables ($COMPOSE_PROJECT)" >&2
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

unified_migration="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c 'SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '\''202612192100_OperationsUnifiedDocuments'\'';' | tr -d '\r')"
test "$unified_migration" = "1" || { echo "Unified document migration not recorded" >&2; exit 1; }
unified_columns="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM information_schema.columns WHERE table_schema='operations' AND ((table_name='operations_documents' AND column_name IN ('document_number','current_version_id','master_document_id')) OR (table_name='operations_document_versions' AND column_name IN ('storage_owner_stage_id','uploaded_by_name','department_code','removed_at_utc','removed_by')));" | tr -d '\r')"
test "$unified_columns" = "8" || { echo "Unified documentary metadata columns incomplete" >&2; exit 1; }
echo "Operations unified documentary schema verified ($COMPOSE_PROJECT)"

transit_column="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM information_schema.columns WHERE table_schema='operations' AND table_name='operations_case_stages' AND column_name='transit_tracking_json' AND data_type='jsonb';" | tr -d '\r')"
test "$transit_column" = "1" || { echo "Transit tracking migration missing" >&2; exit 1; }

urgency_schema="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "
  SELECT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '202612242300_OperationsCaseUrgency')
     AND EXISTS (SELECT 1 FROM information_schema.columns
        WHERE table_schema = 'operations' AND table_name = 'operations_cases' AND column_name = 'is_urgent'
          AND data_type = 'boolean' AND is_nullable = 'NO' AND column_default = 'false');" | tr -d '\r')"
test "$urgency_schema" = "t" || { echo "Operations case urgency migration or column contract missing" >&2; exit 1; }
echo "Operations case urgency migration verified ($COMPOSE_PROJECT)"

requester_schema="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "
  SELECT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '202612282100_OperationsReviewRequester')
     AND (SELECT count(*) FROM information_schema.columns
        WHERE table_schema = 'operations' AND table_name = 'operations_quote_discrepancy_reviews'
          AND column_name IN ('submitted_by','submitted_by_name','submitted_by_team','submitted_at_utc')) = 4;" | tr -d '\r')"
test "$requester_schema" = "t" || { echo "Operations review requester migration or columns missing" >&2; exit 1; }
echo "Operations review requester migration verified ($COMPOSE_PROJECT)"

# Verify the actual running containers, not just the rendered Compose file.
# Never print credentials or the container environment.
expected_workflow="${OPERATIONS_WORKFLOW_2027_ENABLED:-$(read_key OPERATIONS_WORKFLOW_2027_ENABLED)}"
expected_workflow="${expected_workflow:-false}"
case "$expected_workflow" in true|false) ;; *) echo "Invalid Operations workflow feature flag" >&2; exit 1;; esac
if [[ "$COMPOSE_PROJECT" == "dhole-staging" && "$expected_workflow" != "true" ]]; then
  echo "Operations workflow recovery must be enabled in staging" >&2
  exit 1
fi
expected_itinerary="${OPERATIONS_ITINERARY_ENABLED:-$(read_key OPERATIONS_ITINERARY_ENABLED)}"
expected_itinerary="${expected_itinerary:-false}"
case "$expected_itinerary" in true|false) ;; *) echo "Invalid Operations itinerary feature flag" >&2; exit 1;; esac
if [[ "$COMPOSE_PROJECT" == "dhole-staging" && "$expected_itinerary" != "true" ]]; then
  echo "Operations itinerary recovery must be enabled in staging" >&2
  exit 1
fi
for service in operations-api operations-workers; do
  mapfile -t ids < <(docker ps -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT" --filter "label=com.docker.compose.service=$service")
  (( ${#ids[@]} > 0 )) || { echo "Missing running $service ($COMPOSE_PROJECT)" >&2; exit 1; }
  for id in "${ids[@]}"; do
    actual="$(docker exec "$id" sh -c 'printf "%s" "${OperationsWorkflow2027__Enabled:-}"')"
    [[ "$actual" == "$expected_workflow" ]] || { echo "$service workflow flag mismatch ($COMPOSE_PROJECT)" >&2; exit 1; }
    actual_itinerary="$(docker exec "$id" sh -c 'printf "%s" "${OperationsItinerary__Enabled:-}"')"
    [[ "$actual_itinerary" == "$expected_itinerary" ]] || { echo "$service itinerary flag mismatch ($COMPOSE_PROJECT)" >&2; exit 1; }
  done
done
echo "Operations workflow flag verified on API and all workers: $expected_workflow ($COMPOSE_PROJECT)"
echo "Operations itinerary flag verified on API and all workers: $expected_itinerary ($COMPOSE_PROJECT)"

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

# Optional, staging-only, read-only acceptance evidence for a reported regression.
# Report status and counts only; do not print client, user, or document data.
if [[ "$COMPOSE_PROJECT" == "dhole-staging" && -n "${OPERATIONS_WORKFLOW_QA_CASE_ID:-}" ]]; then
  qa_case="$OPERATIONS_WORKFLOW_QA_CASE_ID"
  [[ "$qa_case" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || { echo "Invalid workflow QA case identifier" >&2; exit 1; }
  qa_sql="
    WITH target AS (
      SELECT id, company_id, status, version, modality_code, origin_country_code, destination_country_code
      FROM operations.operations_cases WHERE id='$qa_case'::uuid
    ), departments AS (
      SELECT c.id AS case_id, 'DOCUMENTACION' AS department FROM target c
      UNION ALL
      SELECT c.id, CASE c.destination_country_code WHEN 'CR' THEN 'COSTA_RICA'
        WHEN 'PA' THEN 'PANAMA' ELSE 'DESTINO_' || c.destination_country_code END FROM target c
      WHERE c.destination_country_code IS NOT NULL
    )
    SELECT d.department, coalesce(s.status,'ABSENT'), s.team_id IS NOT NULL,
      (SELECT count(*) FROM operations.operations_stage_assignments x
        WHERE x.case_stage_id=s.id AND x.released_at_utc IS NULL),
      EXISTS (SELECT 1 FROM operations.operations_case_audit_entries a
        WHERE a.case_stage_id=s.id AND a.action_code='operations.workflow.stage.queued'
          AND a.actor_user_id IS NOT NULL AND a.actor_user_id <> '00000000-0000-0000-0000-000000000000'),
      coalesce((SELECT a.after_json->>'reason' FROM operations.operations_case_audit_entries a
        WHERE a.case_stage_id=s.id AND a.action_code='operations.workflow.assignment.pending'
        ORDER BY a.occurred_at_utc DESC LIMIT 1),'-'),
      (SELECT count(*) FROM operations.operations_assignment_rules r
        JOIN operations.operations_teams t ON t.id=r.team_id
        WHERE t.company_id=c.company_id AND t.department_code=d.department AND t.is_active
          AND r.department_code=d.department AND r.is_active
          AND (r.modality_code IS NULL OR r.modality_code=c.modality_code)
          AND (r.origin_country_code IS NULL OR r.origin_country_code=c.origin_country_code)
          AND (r.destination_country_code IS NULL OR r.destination_country_code=CASE WHEN d.department='DOCUMENTACION' THEN c.destination_country_code
            WHEN d.department='COSTA_RICA' THEN 'CR' WHEN d.department='PANAMA' THEN 'PA' ELSE substring(d.department from 9) END)),
      (SELECT count(*) FROM operations.operations_team_members m JOIN operations.operations_teams t ON t.id=m.team_id
        WHERE t.company_id=c.company_id AND t.department_code=d.department AND t.is_active
          AND m.is_available AND m.capacity_points>0), c.status, c.version
    FROM departments d JOIN target c ON c.id=d.case_id
    LEFT JOIN operations.operations_case_stages s ON s.case_id=c.id AND s.department_code=d.department
    ORDER BY d.department;"
  qa_ready=false
  for attempt in 1 2 3 4; do
    qa_result="$(docker exec -e PGOPTIONS='-c default_transaction_read_only=on -c statement_timeout=5000' "$container" psql -X -A -t -F '|' -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "$qa_sql")"
    if printf '%s\n' "$qa_result" | awk -F '|' '$3=="t" && ($4>0 || $2=="COMPLETED") { ready++ } END { exit !(NR==2 && ready==2) }'; then
      qa_ready=true
      break
    fi
    [[ "$attempt" == "4" ]] || sleep 10
  done
  echo "Staging workflow acceptance (department|stage_status|has_team|active_assignments|queue_receipt|historical_pending_reason|matching_rules|available_department_members|case_status|case_version):"
  printf '%s\n' "$qa_result"
  if [[ "$qa_ready" == "true" ]]; then
    echo "Staging workflow assignment acceptance: PASS"
  else
    echo "::warning::Staging workflow assignment acceptance: NOT RESOLVED for the configured QA case"
  fi
fi

# The reported Panama arrival must not be accepted as a completed transfer merely
# because the maritime itinerary leg has arrived. This probe never changes data.
if [[ "$COMPOSE_PROJECT" == "dhole-staging" && -n "${OPERATIONS_TRANSIT_HANDOFF_QA_CASE_ID:-}" ]]; then
  handoff_case="$OPERATIONS_TRANSIT_HANDOFF_QA_CASE_ID"
  [[ "$handoff_case" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || { echo "Invalid Transit QA case identifier" >&2; exit 1; }
  handoff_sql="
    SELECT s.department_code, s.status, s.team_id IS NOT NULL,
      CASE WHEN s.is_routing_stage THEN
        CASE WHEN s.status IN ('READY','IN_PROGRESS') AND s.assignee_id IS NOT NULL THEN 1 ELSE 0 END
        ELSE (SELECT count(*) FROM operations.operations_stage_assignments x WHERE x.case_stage_id=s.id AND x.released_at_utc IS NULL)
      END,
      (SELECT count(*) FROM operations.operations_case_tasks t WHERE t.case_stage_id=s.id AND t.rule_code='TRANSIT_2027_DESTINATION_HANDOVER' AND t.status='COMPLETED'),
      (SELECT count(*) FROM operations.operations_case_tasks t WHERE t.case_stage_id=s.id AND t.rule_code='TRANSIT_2027_DESTINATION_HANDOVER' AND t.status IN ('PENDING','IN_PROGRESS'))
    FROM operations.operations_case_stages s
    WHERE s.case_id='$handoff_case'::uuid ORDER BY s.department_code;"
  leg_sql="
    SELECT l.sequence, l.transport_code, l.destination_kind, l.to_country_code,
      l.status, l.actual_departure_at_utc IS NOT NULL, l.actual_arrival_at_utc IS NOT NULL,
      EXISTS (SELECT 1 FROM operations.operations_case_service_lines x WHERE x.id=l.destination_service_line_id AND x.case_id=l.case_id AND NOT x.requires_pricing_review)
    FROM operations.operations_itinerary_legs l WHERE l.case_id='$handoff_case'::uuid ORDER BY l.sequence;"
  read_qa() { docker exec -e PGOPTIONS='-c default_transaction_read_only=on -c statement_timeout=5000' "$container" psql -X -A -t -F '|' -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "$1"; }
  handoff_ready=false
  for attempt in 1 2 3 4; do
    handoff_result="$(read_qa "$handoff_sql")"
    if printf '%s\n' "$handoff_result" | awk -F '|' '$1=="TRANSITO" && $2=="COMPLETED" && $4==0 && $5>0 && $6==0 { transit=1 } $1=="PANAMA" && (($2=="READY" || $2=="IN_PROGRESS") && $3=="t" && $4>0 || $2=="COMPLETED") { receiver=1 } END { exit !(transit && receiver) }'; then
      handoff_ready=true
      break
    fi
    [[ "$attempt" == "4" ]] || sleep 10
  done
  echo "Transit acceptance (department|stage_status|has_team|effective_operators|completed_handoff_checks|pending_handoff_checks):"
  printf '%s\n' "$handoff_result"
  echo "Transit acceptance (leg_sequence|transport|destination_kind|country|leg_status|has_actual_departure|has_actual_arrival|verified_service):"
  read_qa "$leg_sql"
  if [[ "$handoff_ready" != "true" ]]; then
    echo "::error::Reported Panama handoff remains unresolved; Transit closure, checklist and receiving assignment must agree."
    exit 1
  fi
  echo "Reported Panama handoff acceptance: PASS"
fi

# Verify 7.28.0 additive HUB association after EF startup; never backfill data here.
hub_migration="$(docker exec -e PGOPTIONS='-c default_transaction_read_only=on' "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c 'SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '\''202612220020_OperationsItineraryHubConsolidation'\'';' | tr -d '\r')"
test "$hub_migration" = "1" || { echo "HUB consolidation migration not recorded" >&2; exit 1; }
hub_columns="$(docker exec -e PGOPTIONS='-c default_transaction_read_only=on' "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM information_schema.columns WHERE table_schema='operations' AND table_name='operations_itinerary_legs' AND column_name IN ('consolidation_schedule_id','consolidation_reference_snapshot');" | tr -d '\r')"
test "$hub_columns" = "2" || { echo "HUB consolidation columns missing" >&2; exit 1; }
hub_constraints="$(docker exec -e PGOPTIONS='-c default_transaction_read_only=on' "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM pg_constraint WHERE conrelid='operations.operations_itinerary_legs'::regclass AND conname IN ('fk_operations_itinerary_leg_consolidation','ck_operations_itinerary_leg_consolidation_reference') AND convalidated;" | tr -d '\r')"
test "$hub_constraints" = "2" || { echo "HUB consolidation constraints missing" >&2; exit 1; }
echo "HUB consolidation association migration, columns and constraints verified ($COMPOSE_PROJECT)"
if [[ "$COMPOSE_PROJECT" == "dhole-staging" ]]; then
  docker exec -i -e 'PGOPTIONS=-c default_transaction_read_only=on -c statement_timeout=30000' "$container" psql -X -v ON_ERROR_STOP=1 -U "$user" -d "$db" < scripts/diagnose_transit_hubs_idtra13110.sql
fi

transport_schema="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM information_schema.tables WHERE table_schema='operations' AND table_name IN ('operations_consolidation_transport','operations_consolidation_equipment','operations_consolidation_equipment_assignments');" | tr -d '\r')"
test "$transport_schema" = "3" || { echo "Consolidation transport tables missing" >&2; exit 1; }
transport_leg="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "SELECT count(*) FROM information_schema.columns WHERE table_schema='operations' AND table_name='operations_itinerary_legs' AND column_name='consolidation_transport_snapshot_json' AND data_type='jsonb';" | tr -d '\r')"
test "$transport_leg" = "1" || { echo "Consolidation transport leg snapshot missing" >&2; exit 1; }
transport_migration="$(docker exec "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c 'SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '\''202612230100_OperationsConsolidationTransport'\'';' | tr -d '\r')"
test "$transport_migration" = "1" || { echo "Consolidation transport migration not recorded" >&2; exit 1; }
echo "Consolidation transport tables and leg snapshot verified ($COMPOSE_PROJECT)"

# P0 7.29.2: read-only diagnostic of the reported case, limited to stage/task
# status and presence of recorded review. Never transfer or edit a real case.
if [[ "$COMPOSE_PROJECT" == "dhole-staging" && -n "${OPERATIONS_ARRIVAL_NOTICE_QA_CASE_ID:-}" ]]; then
  notice_case="$OPERATIONS_ARRIVAL_NOTICE_QA_CASE_ID"
  [[ "$notice_case" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || exit 1
  notice_sql="
    SELECT s.status,
      COALESCE(jsonb_typeof(s.transit_tracking_json->'OriginReview')='object',false),
      COALESCE((SELECT string_agg(t.status,',' ORDER BY t.status) FROM operations.operations_case_tasks t WHERE t.case_stage_id=s.id AND t.rule_code='TRANSIT_2027_ORIGIN_REVIEW'),'MISSING'),
      COALESCE((SELECT string_agg(t.status || ':' || t.is_blocking::text,',' ORDER BY t.status) FROM operations.operations_case_tasks t WHERE t.case_stage_id=s.id AND t.rule_code='TRANSIT_2027_ARRIVAL_NOTICE'),'MISSING')
    FROM operations.operations_case_stages s WHERE s.case_id='$notice_case'::uuid AND s.department_code='TRANSITO';"
  notice_result="$(docker exec -e PGOPTIONS='-c default_transaction_read_only=on -c statement_timeout=5000' "$container" psql -X -A -t -F '|' -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "$notice_sql")"
  echo "P0 reported case (stage_status|review_present|origin_review_task_status|arrival_notice_status:blocking):"
  if [[ -n "$notice_result" ]]; then printf '%s\n' "$notice_result"; else echo "Case or Transit stage absent in staging; synthetic PostgreSQL regression required."; fi
fi

financial_status_schema="$(docker exec -e PGOPTIONS='-c default_transaction_read_only=on' "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "
  SELECT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\"='202612242310_OperationsFinancialStatus')
     AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema='operations' AND table_name='operations_cases'
          AND column_name='financial_status_code' AND is_nullable='YES');" | tr -d '\r')"
test "$financial_status_schema" = "t" || { echo "Financial status migration or column missing" >&2; exit 1; }
management_validation_schema="$(docker exec -e PGOPTIONS='-c default_transaction_read_only=on' "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" -c "
  SELECT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\"='202612242320_OperationsManagementValidation')
     AND EXISTS (SELECT 1 FROM information_schema.columns
          WHERE table_schema='operations' AND table_name='operations_case_stages'
          AND column_name='management_validation_pending' AND data_type='boolean' AND is_nullable='NO');" | tr -d '\r')"
test "$management_validation_schema" = "t" || { echo "Management validation migration or column missing" >&2; exit 1; }
echo "Independent financial status schema verified ($COMPOSE_PROJECT)"

if [[ "$COMPOSE_PROJECT" == "dhole" ]]; then
  routing_schema="$(docker exec -i -e PGOPTIONS='-c default_transaction_read_only=on -c statement_timeout=10000' "$container" psql -X -A -t -v ON_ERROR_STOP=1 -U "$user" -d "$db" <<'SQL'
SELECT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId"='202612249901_OperationsRoutingExecution')
   AND EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId"='202612250100_OperationsRoutingStageIdentity')
   AND to_regclass('operations.operations_routing_executions') IS NOT NULL
   AND (SELECT count(*) FROM pg_indexes
        WHERE schemaname='operations' AND tablename='operations_case_stages'
          AND indexname IN ('ux_routing_stage_sequence_live','ux_routing_transfer_request','ix_routing_stage_owner'))=3
   AND (SELECT count(*) FROM pg_indexes
        WHERE schemaname='operations' AND tablename='operations_routing_execution_stages'
          AND indexname IN ('ux_legacy_routing_stage_sequence_live','ux_legacy_routing_transfer_request','ix_legacy_routing_stage_owner'))=3
   AND NOT EXISTS (
        SELECT 1 FROM operations.operations_routing_execution_stages legacy
        LEFT JOIN operations.operations_case_stages stage
          ON stage.id=legacy.id AND stage.case_id=legacy.case_id AND stage.is_routing_stage
        WHERE stage.id IS NULL);
SQL
)"
  test "$routing_schema" = "t" || { echo "Routing stage schema or preserved history missing" >&2; exit 1; }
  echo "Routing stage migration and retained legacy history verified ($COMPOSE_PROJECT)"
fi
