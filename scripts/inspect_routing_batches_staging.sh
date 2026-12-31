#!/usr/bin/env bash
set -euo pipefail
[[ "${GITHUB_REPOSITORY:-}" == CustomCodeCR/DholeOperationsService &&
    "${GITHUB_REF:-}" == refs/heads/fix/operational-routing-13153 && "${GITHUB_EVENT_NAME:-}" == workflow_dispatch ]]
[[ "$SOURCE_RUN" =~ ^[0-9]+$ ]]
source_sha="$(curl -fsS --max-time 20 -H "Authorization: Bearer $GH_TOKEN" \
  "$GITHUB_API_URL/repos/$GITHUB_REPOSITORY/actions/runs/$SOURCE_RUN" | jq -r '
  select(.name == "Deploy Dhole Operations - Staging" and .head_branch == "fix/operational-routing-13153" and .status == "completed")
  | .head_sha')"
[[ "$source_sha" =~ ^[0-9a-f]{40}$ ]]
root="${XDG_STATE_HOME:-$HOME/.local/state}/dhole-operations-routing/$source_sha-$SOURCE_RUN"
[[ -d "$root" && ! -L "$root" && "$(stat -c %a "$root")" == 700 ]]
python3 scripts/report_routing_batches.py "$root" inspect | tee -a "$GITHUB_STEP_SUMMARY"

envfile=/opt/dhole/.env.staging
read_key() { sed -n "s/^$1=//p" "$envfile" | head -n1 | tr -d '\r'; }
db="$(read_key OPERATIONS_DB)"
db="${db:-dhole_operations}"
user="$(read_key POSTGRES_USER)"
[[ "$db" =~ ^[a-z][a-z0-9_]{0,62}$ && -n "$user" ]]
mapfile -t pg < <(docker ps -q --filter 'label=com.docker.compose.project=dhole-staging-infra' --filter 'label=com.docker.compose.service=postgres')
[[ "${#pg[@]}" == 1 ]]
docker exec -i -e 'PGOPTIONS=-c default_transaction_read_only=on -c statement_timeout=30000' "${pg[0]}" \
    psql -wXqAt -v ON_ERROR_STOP=1 -U "$user" -d "$db" <<'SQL' | tee -a "$GITHUB_STEP_SUMMARY"
WITH automatic AS (
    SELECT c.id, c.opening_data_json opening, q.snapshot_json quote, q.commercial_revision, q.accepted_option_id,
           l.snapshot_version, r.plan_json plan
    FROM operations.operations_cases c
    LEFT JOIN operations.operations_accepted_quote_snapshots q ON q.case_id = c.id
      AND q.quote_id = c.source_quote_id AND q.accepted_option_id = c.source_quote_option_id
    LEFT JOIN operations.operations_case_quote_links l ON l.case_id = c.id AND l.is_primary AND l.status = 'ACCEPTED'
      AND l.quote_id = q.quote_id AND l.quote_option_id = q.accepted_option_id
    LEFT JOIN operations.operations_routing_executions r ON r.case_id = c.id
    WHERE c.aperture_type = 'AUTOMATIC'
)
SELECT json_build_object(
    'automaticos', count(*),
    'revision_y_alternativa_coinciden', count(*) FILTER (WHERE commercial_revision = snapshot_version
      AND quote->>'commercialRevision' = commercial_revision::text AND quote->>'acceptedOptionId' = accepted_option_id::text),
    'servicios_aceptados_presentes', count(*) FILTER (WHERE jsonb_typeof(quote->'services') = 'array'
      AND NOT EXISTS (SELECT FROM jsonb_array_elements(CASE WHEN jsonb_typeof(quote->'services') = 'array'
          THEN quote->'services' ELSE '[]'::jsonb END) s WHERE NOT EXISTS (
              SELECT FROM operations.operations_case_service_lines l WHERE l.case_id = automatic.id
                AND l.pricing_service_id::text = s->>'serviceId'))),
    'carga_con_evidencia_en_apertura_y_quo', count(*) FILTER (WHERE quote->'cargo' ?| array['packages','weightKg','volumeCbm','cargoLinesJson']
      AND opening ?| array['packageCount','quotedWeightKg','volumeCbm','cargoDescription']),
    'incoterm_coincide', count(*) FILTER (WHERE nullif(upper(btrim(quote->>'incoterm')), '') = upper(btrim(opening->>'incoterm'))),
    'alcance_comercial_presente', count(*) FILTER (WHERE quote->'commercialRoutingScope'->>'schemaVersion' = '1'),
    'plan_con_equipos', count(*) FILTER (WHERE jsonb_typeof(plan->'Stages') = 'array'
      AND jsonb_array_length(CASE WHEN jsonb_typeof(plan->'Stages') = 'array' THEN plan->'Stages' ELSE '[]'::jsonb END) > 0
      AND NOT jsonb_path_exists(plan, '$.Stages[*] ? (@.TeamId == null)'))
) FROM automatic;
SELECT json_build_object(
    'objetivo', 'B',
    'alcance_en_quo', q.snapshot_json->'commercialRoutingScope'->>'schemaVersion' = '1',
    'pol_cotizado_coincide', lower(q.snapshot_json->'route'->>'polName') LIKE '%shanghai%',
    'poe_cotizado_coincide', lower(q.snapshot_json->'route'->>'poeName') LIKE '%balboa%',
    'pod_cotizado_coincide', lower(q.snapshot_json->'route'->>'podName') LIKE '%san pedro sula%',
    'rutas_fisicas_registradas', (SELECT count(*) FROM operations.operations_itinerary_legs l
        WHERE l.case_id = c.id AND l.status <> 'CANCELLED')
)
FROM operations.operations_cases c
LEFT JOIN operations.operations_accepted_quote_snapshots q ON q.case_id = c.id
    AND q.quote_id = c.source_quote_id AND q.accepted_option_id = c.source_quote_option_id
WHERE regexp_replace(upper(c.idtra), '[^A-Z0-9]', '', 'g') = 'IDTRA99912877';

SQL
