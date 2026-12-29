#!/usr/bin/env bash
# Read-only evidence of current cargo ownership, before and after existing deployment.
set -euo pipefail
: "${DHOLE_ENV_FILE:?}" "${COMPOSE_PROJECT:?}" "${RUNNER_TEMP:?}"
read_key() { grep -m1 "^$1=" "$DHOLE_ENV_FILE" | cut -d= -f2- | tr -d '\r' || true; }
db="$(read_key OPERATIONS_DB)"; db="${db:-dhole_operations}"
user="$(read_key POSTGRES_USER)"
[[ "$db" =~ ^[a-z][a-z0-9_]{0,62}$ ]] && test -n "$user"
case "$COMPOSE_PROJECT" in
  dhole) container=postgres;;
  dhole-staging) container="$(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging-infra' --filter 'label=com.docker.compose.service=postgres' | head -n1)";;
  *) exit 1;;
esac
test -n "$container"
umask 077
baseline="$RUNNER_TEMP/operations-assignment-${GITHUB_RUN_ID:-local}-before.tsv"
current="$baseline.after"
snapshot() {
  docker exec -i "$container" psql -X -q -A -t -F $'\t' -v ON_ERROR_STOP=1 -U "$user" -d "$db" <<'SQL'
BEGIN READ ONLY;
WITH cargo AS (
 SELECT c.id, c.idtra, c.status AS case_status, c.aperture_type, s.id AS stage_id,
 s.department_code, s.status, s.team_id, a.user_id, a.team_id AS assigned_team,
 c.company_id,c.modality_code,c.origin_country_code,c.destination_country_code,c.created_by,
 c.opening_data_json->>'source' AS source, c.opening_data_json->>'shipmentType' AS shipment,
 row_number() OVER (PARTITION BY c.id ORDER BY
 CASE WHEN s.status IN ('READY','IN_PROGRESS') THEN 0 ELSE 1 END,
 CASE WHEN s.department_code = 'COORDINACION_ORIGEN' THEN 1 WHEN s.department_code = 'TRANSITO' THEN 2 ELSE 3 END DESC,
 (s.status = 'IN_PROGRESS') DESC, s.started_at_utc DESC NULLS LAST, s.department_code, s.id) AS rn
 FROM operations.operations_cases c
 JOIN operations.operations_case_stages s ON s.case_id=c.id
 LEFT JOIN operations.operations_stage_assignments a ON a.case_stage_id=s.id AND a.released_at_utc IS NULL
 WHERE c.status IN ('ACTIVE','OPEN','APERTURA_VALIDADA')
 AND s.kind IS DISTINCT FROM 'TRANSVERSAL'
 AND s.status IN ('PENDING','READY','IN_PROGRESS')
 AND (s.department_code IN ('COORDINACION_ORIGEN','TRANSITO','PANAMA','COSTA_RICA') OR s.department_code LIKE 'DESTINO_%')
 AND NOT EXISTS (SELECT 1 FROM operations.operations_case_stages o WHERE o.case_id=c.id
 AND o.department_code='APERTURAS' AND o.status NOT IN ('COMPLETED','SKIPPED'))
 AND (s.status <> 'PENDING' OR s.department_code='COORDINACION_ORIGEN'
 OR EXISTS (SELECT 1 FROM operations.operations_case_audit_entries e WHERE e.case_stage_id=s.id AND e.action_code='operations.workflow.stage.queued'))
)
SELECT id, stage_id, CASE WHEN right(regexp_replace(coalesce(idtra,''),'[^0-9]','','g'),5) IN ('12930','12929','12928','12927')
 THEN right(regexp_replace(idtra,'[^0-9]','','g'),5) ELSE '-' END,
 case_status, aperture_type, department_code, status,
 (team_id IS NOT NULL)::int, coalesce((user_id IS NOT NULL AND assigned_team=team_id)::int,0),
 (SELECT count(*) FROM operations.operations_stage_assignments h WHERE h.case_stage_id=cargo.stage_id AND h.released_at_utc IS NOT NULL)
 , coalesce(modality_code,'-'),coalesce(origin_country_code,'-'),coalesce(destination_country_code,'-'),
 coalesce(source,'-'),coalesce(shipment,'-'),(created_by <> '00000000-0000-0000-0000-000000000000')::int,
 coalesce((SELECT string_agg(o.status,',' ORDER BY o.status) FROM operations.operations_case_stages o
 WHERE o.case_id=cargo.id AND o.department_code='APERTURAS'),'-'),
 (SELECT count(*) FROM operations.operations_aperture_validations v
 JOIN operations.operations_case_stages o ON o.id=v.case_stage_id
 WHERE o.case_id=cargo.id AND o.department_code='APERTURAS' AND v.status='APPROVED'),
 (SELECT count(DISTINCT r.team_id) FROM operations.operations_assignment_rules r
 JOIN operations.operations_teams t ON t.id=r.team_id
 WHERE t.company_id=cargo.company_id AND t.is_active AND r.is_active AND r.department_code=cargo.department_code
 AND t.department_code=cargo.department_code AND (r.modality_code IS NULL OR r.modality_code=cargo.modality_code)
 AND (r.origin_country_code IS NULL OR r.origin_country_code=cargo.origin_country_code)
 AND (r.destination_country_code IS NULL OR r.destination_country_code=cargo.destination_country_code)),
 (SELECT count(*) FROM operations.operations_team_members m JOIN operations.operations_teams t ON t.id=m.team_id
 WHERE t.company_id=cargo.company_id AND t.department_code=cargo.department_code AND t.is_active AND m.is_available
 AND m.capacity_points>0 AND coalesce(m.role_code,'') NOT IN ('LOGISTICS_MANAGER','OPERATIONS_HEAD','ORIGIN_SUPERVISOR','FINANCE_HEAD')),
 coalesce((SELECT e.after_json::jsonb->>'reason' FROM operations.operations_case_audit_entries e
 WHERE e.case_stage_id=cargo.stage_id AND e.action_code='operations.origin.assignment.recovery.blocked'
 ORDER BY e.occurred_at_utc DESC,e.id DESC LIMIT 1),'-'),
 coalesce((SELECT e.after_json::jsonb->>'poolCount' FROM operations.operations_case_audit_entries e
 WHERE e.case_stage_id=cargo.stage_id AND e.action_code='operations.origin.assignment.recovery.blocked'
 ORDER BY e.occurred_at_utc DESC,e.id DESC LIMIT 1),'-'),
 coalesce((SELECT e.after_json::jsonb->>'candidateCount' FROM operations.operations_case_audit_entries e
 WHERE e.case_stage_id=cargo.stage_id AND e.action_code='operations.origin.assignment.recovery.blocked'
 ORDER BY e.occurred_at_utc DESC,e.id DESC LIMIT 1),'-')
FROM cargo WHERE rn=1 ORDER BY id;
ROLLBACK;
SQL
}
report() {
 python3 - "$baseline" "$current" "${1:-$COMPOSE_PROJECT}" <<'PY'
import sys
def load(path):
    return {r[0]:r for r in (line.rstrip('\n').split('\t') for line in open(path)) if len(r)==23}
before=load(sys.argv[1]); after=load(sys.argv[2])
def complete(r): return r[7:9]==['1','1']
missing={k:r for k,r in before.items() if not complete(r)}
recovered=[k for k in missing if k in after and complete(after[k]) and after[k][1]==missing[k][1]]
print(f"Active cargo cases before={len(before)}, missing ownership before={len(missing)}, recovered={len(recovered)}, missing ownership after={sum(not complete(r) for r in after.values())}")
unresolved=[]
for target in ('12930','12929','12928','12927'):
    for label,rows in [('before',before),('after',after)]:
        matches=[r for r in rows.values() if r[2]==target]
        if not matches: print(f"IDTRA999.{target} {label}: no matching active cargo stage")
        for r in matches:
            print(f"IDTRA999.{target} {label}: case={r[3]} aperture={r[4]} stage={r[5]}:{r[6]} team={r[7]} operator={r[8]} released_history={r[9]}")
            print(f"  modality={r[10]} route={r[11]}->{r[12]} source={r[13]} shipment={r[14]} creator_present={r[15]} opening={r[16]} approvals={r[17]} matching_rule_teams={r[18]} dept_available_members={r[19]} worker_reason={r[20]} pools={r[21]} eligible_candidates={r[22]}")
        if label=='after' and (not matches or not all(complete(r) for r in matches)):
            unresolved.append(target)
if sys.argv[3]=='dhole' and unresolved:
    print("::error::Production ownership not verified for "+",".join(unresolved))
    sys.exit(2)
PY
}
report_organigrama_case() {
  local row state origin_user auth_db authorized
  row="$(docker exec -i "$container" psql -X -qAt -F '|' -v ON_ERROR_STOP=1 -U "$user" -d "$db" <<'SQL'
BEGIN READ ONLY;
WITH target AS (
    SELECT id, modality_code, opening_data_json, status, origin_country_code, destination_country_code
    FROM operations.operations_cases
    WHERE sequence_number = 13142 OR upper(regexp_replace(idtra, '[^a-zA-Z0-9]', '', 'g')) IN ('IDTRA13142', 'IDTRA99913142')
), stages AS (
    SELECT s.kind, s.department_code, s.status, t.name, t.department_code AS owner_department,
           m.user_id AS operator_id
    FROM target c
    JOIN operations.operations_case_stages s ON s.case_id = c.id
    LEFT JOIN operations.operations_teams t ON t.id = s.team_id AND t.is_active
    LEFT JOIN operations.operations_stage_assignments a ON a.case_stage_id = s.id
        AND a.released_at_utc IS NULL AND a.team_id = s.team_id
    LEFT JOIN operations.operations_team_members m ON m.team_id = t.id
        AND m.user_id = coalesce(s.assignee_id, a.user_id)
    WHERE s.status NOT IN ('SUPERSEDED', 'SKIPPED', 'CANCELLED')
), origin AS (
    SELECT * FROM stages WHERE kind = 'ORIGIN' OR kind IS NULL AND department_code = 'COORDINACION_ORIGEN'
), facts AS (
    SELECT count(*) = 1 AS found,
      coalesce(bool_or(modality_code = 'FTL' AND concat_ws(' ', opening_data_json->>'incoterm',
        opening_data_json->>'incotermName', opening_data_json->>'incotermCode', opening_data_json->>'incotermCatalogCode')
        ~* '(^|[^A-Z])FCA([^A-Z]|$)'), false) AS ftl_fca,
      string_agg(concat_ws('/', status, origin_country_code, destination_country_code), ',') AS route
    FROM target
)
SELECT CASE WHEN NOT found THEN 'ausente'
    WHEN ftl_fca AND EXISTS (SELECT 1 FROM origin WHERE name = 'Origen · Centroamérica' AND operator_id IS NOT NULL)
      AND NOT EXISTS (SELECT 1 FROM origin WHERE name IS DISTINCT FROM 'Origen · Centroamérica')
      AND EXISTS (SELECT 1 FROM stages WHERE (kind = 'DESTINATION' OR kind IS NULL AND department_code = 'PANAMA')
        AND owner_department = 'PANAMA') THEN 'cobertura verificada'
    ELSE 'pendiente' END,
    (SELECT operator_id FROM origin WHERE name = 'Origen · Centroamérica' AND operator_id IS NOT NULL LIMIT 1),
    'FTL/FCA=' || ftl_fca || '; ruta=' || coalesce(route, '-') || '; etapas=' ||
    coalesce((SELECT string_agg(concat_ws(':', coalesce(kind, department_code), status, name), ', ' ORDER BY kind, department_code)
        FROM stages WHERE kind IN ('ORIGIN', 'DESTINATION', 'HUB') OR department_code IN ('COORDINACION_ORIGEN', 'PANAMA')), '-')
FROM facts;
COMMIT;
SQL
)"
  IFS='|' read -r state origin_user detail <<< "$row"
  if [[ "$state" == 'cobertura verificada' && -s "$baseline.operator" ]]; then
    [[ "$origin_user" == "$(cat "$baseline.operator")" ]] && state=verificado || state='operativo sin confirmar'
  elif [[ "$state" == 'cobertura verificada' ]]; then
    auth_db="$(read_key AUTH_DB)"; auth_db="${auth_db:-dhole_auth}"
    authorized="$(docker exec -i "$container" psql -X -qAt -v ON_ERROR_STOP=1 -v origin_user="$origin_user" -U "$user" -d "$auth_db" <<'SQL'
BEGIN READ ONLY;
SELECT EXISTS (SELECT 1 FROM auth."Users" WHERE id = :'origin_user'::uuid
  AND translate(lower(display_name), 'áéíóú', 'aeiou') LIKE '%maria%fernanda%solis%');
COMMIT;
SQL
)" || authorized=f
    [[ "$authorized" == t ]] && state=verificado || state='operativo sin confirmar'
  fi
  echo "IDTRA13142 $state · $detail"
}
case "${1:?before or after}" in
 recover-operator)
   [[ "$COMPOSE_PROJECT" == dhole && "$(jq -r .releaseId version.json)" == DH-20261229-OPERATIONS-ROAD-74715 ]]
   case_id="$(docker exec -i "$container" psql -X -qAt -v ON_ERROR_STOP=1 -U "$user" -d "$db" <<'SQL'
BEGIN READ ONLY;
SELECT id FROM operations.operations_cases
WHERE (sequence_number = 13142 OR upper(regexp_replace(idtra, '[^a-zA-Z0-9]', '', 'g')) IN ('IDTRA13142', 'IDTRA99913142'))
  AND modality_code = 'FTL' AND origin_country_code = 'CR' AND destination_country_code = 'PA';
COMMIT;
SQL
)"
   if [[ ! "$case_id" =~ ^[a-f0-9-]{36}$ ]]; then
     echo "::error::Could not identify a unique FTL case on the Costa Rica–Panama route"
     exit 2
   fi
   regional_users="$(docker exec -i "$container" psql -X -qAt -v ON_ERROR_STOP=1 -v case_id="$case_id" -U "$user" -d "$db" <<'SQL'
BEGIN READ ONLY;
SELECT coalesce(string_agg(DISTINCT m.user_id::text, ','), '')
FROM operations.operations_cases c
JOIN operations.operations_teams t ON t.company_id = c.company_id AND t.is_active
  AND t.department_code = 'COORDINACION_ORIGEN' AND t.name = 'Origen · Centroamérica'
JOIN operations.operations_team_members m ON m.team_id = t.id AND m.is_available
WHERE c.id = :'case_id'::uuid;
COMMIT;
SQL
)"
   auth_db="$(read_key AUTH_DB)"; auth_db="${auth_db:-dhole_auth}"
   matches="$(docker exec -i "$container" psql -X -qAt -F '|' -v ON_ERROR_STOP=1 -v regional_users="$regional_users" -U "$user" -d "$auth_db" <<'SQL'
BEGIN READ ONLY;
WITH eligible AS (
  SELECT id, translate(lower(concat_ws(' ', display_name, user_name)), 'áéíóú', 'aeiou') AS label
  FROM auth."Users"
  WHERE id = ANY(string_to_array(:'regional_users', ',')::uuid[])
    AND is_active AND NOT is_deleted AND NOT is_locked
), named AS (
  SELECT id, (label LIKE '%fernanda%')::int AS specificity
  FROM eligible WHERE label LIKE '%maria%' AND label LIKE '%solis%'
), best AS (
  SELECT id FROM named WHERE specificity = (SELECT max(specificity) FROM named)
)
SELECT count(*), CASE WHEN count(*) = 1 THEN min(id::text) END FROM best;
COMMIT;
SQL
)"
   IFS='|' read -r match_count operator_id <<< "$matches"
   if [[ "$match_count" != 1 || ! "$operator_id" =~ ^[a-f0-9-]{36}$ ]]; then
     echo "::error::IDTRA13142: Regional has $match_count active Auth identities matching María Solís"
     exit 2
   fi
   docker exec "${2:?operations worker container}" dotnet /app/Dhole.Operations.Workers.dll --recover-road-ownership "$case_id" "$operator_id"
   printf '%s\n' "$operator_id" > "$baseline.operator";;
 before)
   for attempt in 1 2 3; do
     if snapshot > "$baseline"; then break; fi
     if [[ "$attempt" == 3 ]]; then exit 1; fi
     sleep 10
   done
   test -s "$baseline" || { echo "No active cargo rows at baseline"; }
   if [[ "$(jq -r .releaseId version.json)" == DH-20261229-OPERATIONS-ROAD-74715 ]]; then
     date -u +%FT%TZ > "$baseline.started"
     report_organigrama_case
   fi
   echo "Assignment evidence baseline captured"
   # Make the original baseline durable in the job log even if later SQL connections fail.
   cp "$baseline" "$current"; report baseline; rm -f "$current";;
 after)
   test -f "$baseline"
   for attempt in 1 2 3 4 5; do
     if snapshot > "$current.next"; then mv "$current.next" "$current"; else
       rm -f "$current.next"
       if [[ "$attempt" != 5 ]]; then sleep 15; continue; fi
       break
     fi
     if ! awk -F '\t' '$3!="-" && ($8!=1 || $9!=1){found=1} END {exit !found}' "$current"; then break; fi
     if [[ "$attempt" != 5 ]]; then sleep 15; fi
   done
   test -f "$current" || { echo "::error::No successful post-deploy database snapshot"; exit 1; }
   result=0; report || result=$?
   if [[ "$COMPOSE_PROJECT" == dhole-staging && "$(jq -r .releaseId version.json)" == DH-20261228-ORGANIGRAMA-OPERATIVO-74712 ]]; then
     report_organigrama_case
   fi
   if [[ "$(jq -r .releaseId version.json)" == DH-20261229-OPERATIONS-ROAD-74715 ]]; then
     case_report="$(report_organigrama_case)"
     echo "$case_report"
     docker exec -i "$container" psql -X -qAt -v ON_ERROR_STOP=1 -v since="$(cat "$baseline.started")" -U "$user" -d "$db" <<'SQL'
BEGIN READ ONLY;
SELECT 'Expedientes con cobertura corregida: ' || count(DISTINCT case_id)
FROM operations.operations_case_audit_entries
WHERE occurred_at_utc >= :'since'::timestamptz AND action_code IN
  ('operations.regional.assignment.repaired', 'operations.routing.coverage.repaired');
COMMIT;
SQL
     if [[ "$COMPOSE_PROJECT" == dhole && "$case_report" != 'IDTRA13142 verificado · '* ]]; then result=2; fi
   fi
   rm -f "$baseline" "$baseline.started" "$baseline.operator" "$current"
   exit "$result";;
 *) exit 1;;
esac
