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
 row_number() OVER (PARTITION BY c.id ORDER BY
 CASE WHEN s.status IN ('READY','IN_PROGRESS') THEN 0 ELSE 1 END,
 CASE WHEN s.department_code = 'COORDINACION_ORIGEN' THEN 1 WHEN s.department_code = 'TRANSITO' THEN 2 ELSE 3 END DESC,
 (s.status = 'IN_PROGRESS') DESC, s.started_at_utc DESC NULLS LAST, s.department_code, s.id) AS rn
 FROM operations.operations_cases c
 JOIN operations.operations_case_stages s ON s.case_id=c.id
 LEFT JOIN operations.operations_stage_assignments a ON a.case_stage_id=s.id AND a.released_at_utc IS NULL
 WHERE c.status IN ('ACTIVE','OPEN','APERTURA_VALIDADA')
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
FROM cargo WHERE rn=1 ORDER BY id;
ROLLBACK;
SQL
}
report() {
 python3 - "$baseline" "$current" <<'PY'
import sys
def load(path):
    return {r[0]:r for r in (line.rstrip('\n').split('\t') for line in open(path)) if len(r)==10}
before=load(sys.argv[1]); after=load(sys.argv[2])
def complete(r): return r[7:9]==['1','1']
missing={k:r for k,r in before.items() if not complete(r)}
recovered=[k for k in missing if k in after and complete(after[k])]
print(f"Active cargo cases before={len(before)}, missing ownership before={len(missing)}, recovered={len(recovered)}, missing ownership after={sum(not complete(r) for r in after.values())}")
for target in ('12930','12929','12928','12927'):
    for label,rows in [('before',before),('after',after)]:
        matches=[r for r in rows.values() if r[2]==target]
        if not matches: print(f"IDTRA999.{target} {label}: no matching active cargo stage")
        for r in matches: print(f"IDTRA999.{target} {label}: case={r[3]} aperture={r[4]} stage={r[5]}:{r[6]} team={r[7]} operator={r[8]} released_history={r[9]}")
PY
}
case "${1:?before or after}" in
 before) snapshot > "$baseline"; echo "Assignment evidence baseline captured";;
 after)
   test -f "$baseline"
   for attempt in 1 2 3 4; do
     snapshot > "$current"
     if ! awk -F '\t' '$3!="-" && ($8!=1 || $9!=1){found=1} END {exit !found}' "$current"; then break; fi
     if [[ "$attempt" != 4 ]]; then sleep 15; fi
   done
   report
   rm -f "$baseline" "$current";;
 *) exit 1;;
esac
