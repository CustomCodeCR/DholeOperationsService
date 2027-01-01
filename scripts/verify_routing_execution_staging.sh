#!/usr/bin/env bash
# Phase 5: staging-only read-only verification. No historic snapshots are rebuilt.
set -euo pipefail
[[ "${COMPOSE_PROJECT:-}" == dhole-staging && "${DHOLE_NETWORK:-}" == dhole-staging ]]
[[ "${GITHUB_REF:-}" == refs/heads/develop ||
    ( "${GITHUB_EVENT_NAME:-}" == workflow_dispatch && "${GITHUB_REF:-}" == refs/heads/fix/operational-routing-13153 &&
      "${GITHUB_REPOSITORY:-}" == CustomCodeCR/DholeOperationsService &&
      "$(jq -r .releaseId version.json)" == DH-20261231-OPERATIONAL-ROUTING-7483 ) ]]
[[ "${DHOLE_ENV_FILE##*/}" == .env.staging && -r "$DHOLE_ENV_FILE" ]]
read_key() { grep -m1 "^$1=" "$DHOLE_ENV_FILE" | cut -d= -f2- | tr -d '\r' || true; }
db="$(read_key OPERATIONS_DB)"; db="${db:-dhole_operations}"
user="$(read_key POSTGRES_USER)"
[[ "$db" =~ ^[a-z][a-z0-9_]{0,62}$ && -n "$user" ]]
mapfile -t pg < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging-infra' --filter 'label=com.docker.compose.service=postgres')
[[ "${#pg[@]}" == 1 ]]
psql=(docker exec -i -e 'PGOPTIONS=-c default_transaction_read_only=on -c statement_timeout=30000' "${pg[0]}" psql -X -w -At -v ON_ERROR_STOP=1 -U "$user" -d "$db")
schema="$("${psql[@]}" -c "SELECT EXISTS (SELECT 1 FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\"='202612250100_OperationsRoutingStageIdentity') AND to_regclass('operations.operations_routing_executions') IS NOT NULL AND to_regclass('operations.operations_case_stages') IS NOT NULL AND (SELECT count(*) FROM pg_indexes WHERE schemaname='operations' AND indexname IN ('ux_routing_stage_sequence_live','ux_routing_transfer_request','ix_routing_stage_owner'))=3;")"
[[ "$schema" == t ]] || { echo "::error::Routing execution migration, tables or indexes missing"; exit 1; }
mapfile -t api < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging' --filter 'label=com.docker.compose.service=operations-api')
[[ "${#api[@]}" == 1 ]]
# Only one explicit switch is inspected, not environment secrets.
docker inspect --format '{{json .Config.Env}}' "${api[0]}" | python3 -c 'import json,sys; env=dict(x.split("=",1) for x in json.load(sys.stdin) if "=" in x); assert env.get("OperationsRoutingExecution__Enabled","").lower()=="true", "Staging dynamic routing opt-in not enabled"'
if [[ "$(jq -r .releaseId version.json)" == DH-20261228-OPERATIONS-ASSEMBLY-74612 ]]; then
  "${psql[@]}" <<'SQL'
WITH target AS (
  SELECT id FROM operations.operations_cases WHERE id='fad295ca-7903-407a-84e2-9216406bd611'
)
SELECT json_build_object(
  'caseFound', EXISTS (SELECT FROM target),
  'acceptedScope', EXISTS (SELECT FROM operations.operations_accepted_quote_snapshots q JOIN target t ON q.case_id=t.id
    WHERE q.snapshot_json->'commercialRoutingScope'->>'schemaVersion'='1'),
  'planStages', (SELECT jsonb_array_length(r.plan_json->'Stages') FROM operations.operations_routing_executions r JOIN target t ON r.case_id=t.id),
  'planSegments', (SELECT jsonb_array_length(r.plan_json->'Segments') FROM operations.operations_routing_executions r JOIN target t ON r.case_id=t.id),
  'materializedStages', (SELECT count(*) FROM operations.operations_case_stages s JOIN target t ON s.case_id=t.id
    WHERE s.is_routing_stage AND s.status <> 'SUPERSEDED'),
  'itineraryLegs', (SELECT count(*) FROM operations.operations_itinerary_legs l JOIN target t ON l.case_id=t.id WHERE l.status <> 'CANCELLED')
);
SQL
  exit 0
fi
report="${RUNNER_TEMP:?}/operations-routing-phase5.tsv"
"${psql[@]}" -F $'\t' > "$report" <<'SQL'
BEGIN READ ONLY;
SELECT 'cases_total',count(*) FROM operations.operations_cases
UNION ALL SELECT 'cases_without_dynamic_execution',count(*) FROM operations.operations_cases c WHERE NOT EXISTS (SELECT 1 FROM operations.operations_routing_executions r WHERE r.case_id=c.id)
UNION ALL SELECT 'manual_cases_without_dynamic_execution',count(*) FROM operations.operations_cases c WHERE c.aperture_type='MANUAL' AND NOT EXISTS (SELECT 1 FROM operations.operations_routing_executions r WHERE r.case_id=c.id)
UNION ALL SELECT 'active_cases_without_dynamic_execution',count(*) FROM operations.operations_cases c WHERE c.status IN ('ACTIVE','OPEN','APERTURA_VALIDADA') AND NOT EXISTS (SELECT 1 FROM operations.operations_routing_executions r WHERE r.case_id=c.id)
UNION ALL SELECT 'ready_routes_without_operator',count(*) FROM operations.operations_case_stages s JOIN operations.operations_cases c ON c.id=s.case_id WHERE s.is_routing_stage AND s.kind <> 'TRANSVERSAL' AND s.status IN ('READY','IN_PROGRESS') AND s.assignee_id IS NULL AND c.status NOT IN ('CANCELLED','COMPLETED')
UNION ALL SELECT 'legacy_stages_recovered',count(*) FROM operations.operations_case_audit_entries a WHERE a.action_code='operations.routing.recovered.legacy-stage'
UNION ALL SELECT 'accepted_snapshots_v1',count(*) FROM operations.operations_accepted_quote_snapshots WHERE snapshot_json->'commercialRoutingScope'->>'schemaVersion'='1'
UNION ALL SELECT 'accepted_snapshots_without_v1',count(*) FROM operations.operations_accepted_quote_snapshots WHERE (snapshot_json->'commercialRoutingScope'->>'schemaVersion') IS DISTINCT FROM '1'
UNION ALL SELECT 'routes_prepared',count(*) FROM operations.operations_routing_executions WHERE state='PREPARED'
UNION ALL SELECT 'routes_active',count(*) FROM operations.operations_routing_executions WHERE state='ACTIVE'
UNION ALL SELECT 'routes_completed',count(*) FROM operations.operations_routing_executions WHERE state='COMPLETED'
UNION ALL SELECT 'violations_multiple_ready',count(*) FROM (SELECT case_id FROM operations.operations_case_stages WHERE is_routing_stage AND kind <> 'TRANSVERSAL' AND status IN ('READY','IN_PROGRESS') GROUP BY case_id HAVING count(*)>1) x
UNION ALL SELECT 'violations_transversal_transfer',count(*) FROM operations.operations_case_stages WHERE is_routing_stage AND kind = 'TRANSVERSAL' AND transfer_request_id IS NOT NULL
UNION ALL SELECT 'violations_cross_company_team',count(*) FROM operations.operations_case_stages s JOIN operations.operations_cases c ON c.id=s.case_id JOIN operations.operations_teams t ON t.id=s.team_id WHERE s.is_routing_stage AND c.company_id<>t.company_id
UNION ALL SELECT 'violations_active_without_ready',count(*) FROM operations.operations_routing_executions r JOIN operations.operations_cases c ON c.id=r.case_id WHERE r.state='ACTIVE' AND c.status NOT IN ('CANCELLED','COMPLETED') AND NOT EXISTS (SELECT 1 FROM operations.operations_case_stages s WHERE s.case_id=r.case_id AND s.is_routing_stage AND s.kind <> 'TRANSVERSAL' AND s.status IN ('READY','IN_PROGRESS'))
UNION ALL SELECT 'violations_legacy_dynamic_overlap',count(*) FROM operations.operations_routing_executions r WHERE r.state IN ('PREPARED','ACTIVE') AND EXISTS (SELECT 1 FROM operations.operations_case_stages s WHERE s.case_id=r.case_id AND NOT s.is_routing_stage AND s.department_code NOT IN ('APERTURAS','DOCUMENTACION','FINANZAS') AND s.status IN ('READY','IN_PROGRESS'));
ROLLBACK;
SQL
cat "$report"
for key in violations_multiple_ready violations_transversal_transfer violations_cross_company_team violations_active_without_ready violations_legacy_dynamic_overlap; do
  [[ "$(awk -F '\t' -v key="$key" '$1==key {print $2}' "$report")" == 0 ]] || { echo "::error::Routing invariant failed: $key"; exit 1; }
done
if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  { printf '### Routing phase 5 — PostgreSQL read-only evidence\n\n| Metric | Count |\n|---|---:|\n'; awk -F '\t' 'NF==2 {printf "| %s | %s |\n",$1,$2}' "$report"; } >> "$GITHUB_STEP_SUMMARY"
fi
echo "Routing schema, opt-in switch and persisted invariants verified; no historical writes performed."
