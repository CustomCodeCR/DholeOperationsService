#!/usr/bin/env bash
set -euo pipefail
umask 077

mode="${1:?backup, diagnose or apply}"
environment="${2:-staging}"
[[ "$mode" == backup || "$mode" == diagnose || "$mode" == apply ]]
report_directory="${XDG_STATE_HOME:-$HOME/.local/state}/dhole-operations-routing"
if [[ "$environment" == production ]]; then
    [[ "${DHOLE_ROUTING_WORKER_SHA:-}" =~ ^[0-9a-f]{40}$ && "${DHOLE_ROUTING_RUN:-}" =~ ^[0-9]{8}-[0-9]{6}$ ]]
    [[ "$(git rev-parse HEAD)" == "$DHOLE_ROUTING_WORKER_SHA" ]]
    if [[ "$(jq -r .releaseId version.json)" =~ ^DH-20270101-OPERATIONAL-ROUTING-748(8|10|11)$ ]]; then
        export DHOLE_ROUTING_UNIVERSAL=1 DHOLE_ROUTING_BY_MODE=0 DHOLE_ROUTING_DESTINATION_ONLY=0 DHOLE_ROUTING_REGIONAL_ONLY=0
    fi
    if [[ "$(jq -r .releaseId version.json)" == DH-20270101-OPERATIONAL-ROUTING-74811 ]]; then
        export DHOLE_ROUTING_DATA_CORRECTION=1
    fi
    [[ "$mode" != apply || "${DHOLE_ROUTING_APPROVED_RUN:-}" == "$DHOLE_ROUTING_RUN" ]]
    sha="$DHOLE_ROUTING_WORKER_SHA"
    run="$DHOLE_ROUTING_RUN"
    report_directory="$report_directory/production"
    worker_project=dhole
    worker_tag="latest-${sha::12}"
    pg=(postgres)
    lock_dir="$HOME/.local/state/dhole-deploy-locks"
    mkdir -m 700 -p -- "$lock_dir"
    exec 8>"$lock_dir/host-infrastructure.lock"
    flock -x -n 8
else
    [[ "$environment" == staging ]]
    case "$(jq -r .releaseId version.json)" in
        DH-20261231-OPERATIONAL-ROUTING-7483) ;;
        DH-20261231-OPERATIONAL-ROUTING-MODE-748[567]) export DHOLE_ROUTING_BY_MODE=1 ;;
        *) exit 0 ;;
    esac
    [[ "${GITHUB_REPOSITORY:-}" == CustomCodeCR/DholeOperationsService ]]
    [[ "${COMPOSE_PROJECT:-}" == dhole-staging && "${DHOLE_NETWORK:-}" == dhole-staging ]]
    [[ "${GITHUB_REF:-}" == refs/heads/develop ||
        ( "${GITHUB_EVENT_NAME:-}" == workflow_dispatch && "${GITHUB_REF:-}" == refs/heads/fix/operational-routing-13153 ) ]]
    [[ "${DHOLE_ENV_FILE##*/}" == .env.staging && -r "$DHOLE_ENV_FILE" ]]
    [[ "${GITHUB_SHA:-}" =~ ^[0-9a-f]{40}$ && "${GITHUB_RUN_ID:-}" =~ ^[0-9]+$ ]]
    sha="$GITHUB_SHA"
    run="$GITHUB_RUN_ID"
    worker_project=dhole-staging
    worker_tag="staging-${sha::12}"
    mapfile -t pg < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging-infra' --filter 'label=com.docker.compose.service=postgres')
    [[ "${#pg[@]}" == 1 ]]
fi

root="$report_directory/$sha-$run"
mkdir -m 700 -p -- "$root"
[[ ! -L "$report_directory" && ! -L "$root" && "$(stat -c %a "$root")" == 700 ]]
exec 9>"$report_directory/.$environment-batches.lock"
flock -n 9
lease() {
    [[ "$environment" == production ]] ||
        [[ -f "${DHOLE_DEPLOY_LEASE_READY:?}" && "$(awk '{print $22}' "/proc/${DHOLE_DEPLOY_LEASE_PID:?}/stat")" == "${DHOLE_DEPLOY_LEASE_START:?}" ]]
}
lease

mapfile -t workers < <(docker ps -q --filter "label=com.docker.compose.project=$worker_project" --filter 'label=com.docker.compose.service=operations-workers')
if [[ "$environment" == production ]]; then
    [[ "${#workers[@]}" == 1 && "$(docker inspect --format '{{.State.Running}}' postgres)" == true ]]
    db_name="$(docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "${workers[0]}" |
        awk -F';' '/^ConnectionStrings__Postgres=Host=postgres;/ {
            for (i = 2; i <= NF; i++) if ($i ~ /^Database=/) print substr($i, 10)
        }')"
    db_user="$(docker exec postgres sh -ec 'printf "%s" "$POSTGRES_USER"')"
else
    read_key() { sed -n "s/^$1=//p" "$DHOLE_ENV_FILE" | head -n1 | tr -d '\r'; }
    db_name="$(read_key OPERATIONS_DB)"
    db_name="${db_name:-dhole_operations}"
    db_user="$(read_key POSTGRES_USER)"
fi
[[ "$db_name" =~ ^[a-z][a-z0-9_]{0,62}$ && -n "$db_user" ]]
psql=(docker exec -i -e 'PGOPTIONS=-c default_transaction_read_only=on' "${pg[0]}" psql -wXqAt -v ON_ERROR_STOP=1 -U "$db_user" -d "$db_name")
identity="$("${psql[@]}" -c 'SELECT current_database(), system_identifier FROM pg_control_system()')"
[[ "$identity" == "$db_name|"* ]]
if [[ "$mode" == backup && ! -s "$root/backup.sha256" ]]; then
    printf '%s\n' "$identity" > "$root/database"
    docker exec -e 'PGOPTIONS=-c default_transaction_read_only=on' "${pg[0]}" pg_dump -wFc -U "$db_user" -d "$db_name" > "$root/operations.dump.tmp"
    docker exec -i "${pg[0]}" pg_restore --list < "$root/operations.dump.tmp" | grep 'TABLE DATA operations operations_cases' > "$root/archive-check"
    docker exec -i "${pg[0]}" pg_restore --file=/dev/null < "$root/operations.dump.tmp"
    mv -- "$root/operations.dump.tmp" "$root/operations.dump"
    (cd "$root" && sha256sum operations.dump > backup.sha256.tmp && mv backup.sha256.tmp backup.sha256)
fi
[[ "$(cat "$root/database")" == "$identity" ]]
(cd "$root" && sha256sum --status -c backup.sha256)
if [[ "$mode" == backup ]]; then
    printf 'Respaldo verificado de Operations (%s, ejecución %s).\n' "$environment" "$run"
    exit 0
fi
[[ "$mode" == diagnose || "$mode" == apply ]]

[[ "${#workers[@]}" == 1 ]]
test "$(docker inspect --format '{{.Image}}' "${workers[0]}")" = "$(docker image inspect --format '{{.Id}}' "dhole/operations-workers:$worker_tag")"
worker() {
    local action="$1" cursor="${2:-}"
    lease
    docker exec -i -e "DHOLE_ROUTING_RECONCILIATION_${environment^^}=1" -e DHOLE_ROUTING_BATCHED=1 \
        -e "DHOLE_ROUTING_DATA_CORRECTION=${DHOLE_ROUTING_DATA_CORRECTION:-0}" \
        -e "DHOLE_ROUTING_BY_MODE=${DHOLE_ROUTING_BY_MODE:-0}" -e "DHOLE_ROUTING_AFTER_CASE=$cursor" \
        -e "DHOLE_ROUTING_DESTINATION_ONLY=${DHOLE_ROUTING_DESTINATION_ONLY:-0}" -e "DHOLE_ROUTING_REGIONAL_ONLY=${DHOLE_ROUTING_REGIONAL_ONLY:-0}" "${workers[0]}" \
        dotnet /app/Dhole.Operations.Workers.dll "--reconcile-routing-$environment" "$action"
}
scan() {
    local pass="$1" cursor='' output
    mkdir -p -- "$root/$pass"
    while true; do
        output="$root/$pass/${cursor:-first}.json"
        if [[ ! -s "$output" ]]; then
            if [[ "$environment" == production ]]; then
                worker diagnose "$cursor" < "$root/itineraries.json" > "$output.tmp"
            else
                worker diagnose "$cursor" </dev/null > "$output.tmp"
            fi
            jq -e '(.rows | type == "array") and (.total | type == "number")' "$output.tmp" >/dev/null
            mv -- "$output.tmp" "$output"
        fi
        cursor="$(jq -r '.rows[-1].caseId // empty' "$output")"
        [[ -n "$cursor" ]] || break
    done
    if [[ "$environment" == production ]]; then
        # Compare the actual IDs so inserts behind the cursor cannot silently disappear from the report.
        jq -r '.rows[].caseId' "$root/$pass/"*.json | LC_ALL=C sort > "$root/$pass.ids.tmp"
        "${psql[@]}" -c 'SELECT id FROM operations.operations_cases ORDER BY id' > "$root/$pass.current.tmp"
        cmp -s "$root/$pass.ids.tmp" "$root/$pass.current.tmp" || {
            printf 'El universo cambió durante %s. Conserve los puntos de control e inicie otra ejecución.\n' "$pass" >&2
            return 1
        }
    fi
}
apply_batches() {
    local pass="$1" input output
    mkdir -p -- "$root/$pass-applied"
    for input in "$root/$pass/"*.json; do
        output="$root/$pass-applied/${input##*/}"
        [[ ! -s "$output" ]] || continue
        jq '.rows' "$input" | worker apply > "$output.tmp"
        jq -e '(.applied | type == "array") and (.evidence | all(.audit and .outboxCount == 1))' "$output.tmp" >/dev/null
        mv -- "$output.tmp" "$output"
    done
}

capture_targets() {
    "${psql[@]}" > "$1" <<'SQL'
SELECT coalesce(jsonb_agg(jsonb_build_object(
    'idtra', c.idtra, 'caseVersion', c.version, 'caseStatus', c.status,
    'plan', coalesce(h.after_json, r.plan_json), 'routingState', r.state) ORDER BY c.idtra), '[]'::jsonb)
FROM operations.operations_cases c
LEFT JOIN operations.operations_routing_executions r ON r.case_id = c.id
LEFT JOIN LATERAL (
    SELECT a.after_json FROM operations.operations_case_audit_entries a
    WHERE a.case_id = c.id AND a.action_code = 'operations.routing.historical-plan-recorded'
    ORDER BY a.occurred_at_utc DESC, a.id DESC LIMIT 1
) h ON true
WHERE regexp_replace(upper(c.idtra), '[^A-Z0-9]', '', 'g') IN ('IDTRA13153','IDTRA99912877','IDTRA13151','IDTRA13088');
SQL
}

if [[ "$mode" != apply || "$environment" == staging ]]; then
    if [[ "$environment" == production ]]; then
        if [[ ! -e "$root/itineraries.json" ]]; then
            if [[ -n "${DHOLE_ROUTING_INPUTS_FILE:-}" ]]; then
                jq -es 'select(length == 1) | .[0] | objects' "$DHOLE_ROUTING_INPUTS_FILE" > "$root/itineraries.json.tmp"
            else
                printf '{}\n' > "$root/itineraries.json.tmp"
            fi
            mv -- "$root/itineraries.json.tmp" "$root/itineraries.json"
        fi
    fi
    scan before
    if [[ "$environment" == production ]]; then
        jq -se 'all(.[].rows[]; .result != "ERROR")' "$root/before/"*.json >/dev/null
        capture_targets "$root/requested-plans-before.json"
        (cd "$root" && sha256sum itineraries.json requested-plans-before.json before/*.json > diagnosis.sha256.tmp && mv diagnosis.sha256.tmp diagnosis.sha256)
    fi
fi
if [[ "$mode" == apply ]]; then
    if [[ "$environment" == production ]]; then
        (cd "$root" && sha256sum --status -c diagnosis.sha256)
    fi
    apply_batches before
    scan after
    apply_batches after
    scan verified
    capture_targets "$root/requested-plans.json"
    archive="$report_directory/$sha.tar.gz"
    [[ "$environment" != production ]] || archive="$report_directory/$sha-$run.tar.gz"
    files=(before before-applied after after-applied verified requested-plans.json)
    [[ "$environment" != production ]] || files+=(requested-plans-before.json)
    tar -C "$root" -czf "$archive.tmp" "${files[@]}"
    mv -- "$archive.tmp" "$archive"
fi
if [[ "$environment" == production ]]; then
    python3 scripts/report_routing_batches.py "$root" "$mode" "$environment" > "$root/summary.md"
else
    python3 scripts/report_routing_batches.py "$root" "$mode" | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
fi
