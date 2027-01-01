import json
import os
import sys
import re
import unicodedata
from collections import Counter
from pathlib import Path


def pages(root, name):
    return [json.loads(path.read_text()) for path in (root / name).glob("*.json")]


def inventory(root, name):
    batches = pages(root, name)
    rows = [row for batch in batches for row in batch["rows"]]
    cases = {row["caseId"]: row for row in rows}
    if len(cases) != len(rows) or not batches:
        raise RuntimeError(f"Invalid inventory: {name}")
    total = max(batch["total"] for batch in batches)
    return cases, total


def applied(root, name):
    batches = pages(root, name)
    if not batches or any(row["result"] == "ERROR" for batch in batches for row in batch["applied"]):
        raise RuntimeError(f"Missing batches or apply errors: {name}")
    return {row["caseId"] for batch in batches for row in batch["applied"] if row["changed"]}


def verified_requested_routes(root, rows):
    expected = {
        "IDTRA13153": [("ORIGIN", "shanghai"), ("HUB", "balboa"), ("DESTINATION", "san jose")],
        "IDTRA99912877": [("ORIGIN", "shanghai"), ("HUB", "balboa"), ("HUB", "san jose"),
                         ("DESTINATION", "san pedro sula")],
    }

    def normalize(value):
        return "".join(c for c in unicodedata.normalize("NFD", value.casefold()) if not unicodedata.combining(c))

    outcomes = {key: {"resultado": "ausente"} for key in expected}
    diagnostics = {re.sub(r"[^A-Z0-9]", "", row["idtra"].upper()): row for row in rows.values()}
    for case in json.loads((root / "requested-plans.json").read_text()):
        key = re.sub(r"[^A-Z0-9]", "", case["idtra"].upper())
        plan = case.get("plan") or {}
        stages = [stage for stage in plan.get("Stages", []) if stage["Kind"] in ("ORIGIN", "HUB", "DESTINATION")]
        route = expected.get(key, [])
        if key not in expected:
            continue
        matches = [kind == stage["Kind"] and location in normalize(stage["LocationLabel"]) and bool(stage.get("TeamId"))
                   for (kind, location), stage in zip(route, stages)]
        verified = len(route) == len(stages) and all(matches)
        outcomes[key] = {
            "resultado": "verificado" if verified else "plan distinto" if plan else "presente sin plan",
            "estado": case["caseStatus"],
            "etapas": [(stage["Kind"], stage["Country"]) for stage in stages],
            "coincidencias": matches,
            "motivos": [reason if re.fullmatch(r"MISSING_OPENING_FIELD:[A-Za-z0-9_]{1,64}", reason)
                        else reason.split(":", 1)[0] for reason in diagnostics.get(key, {}).get("reasons", [])],
        }
    return list(outcomes.values())


def individual_report(root, before, after, changed):
    report = []
    attempted = {}
    changes = {}
    for kind in ("before-applied", "after-applied"):
        for batch in pages(root, kind):
            for item in batch["applied"]:
                attempted[item["caseId"]] = item
                if item["changed"]:
                    changes[item["caseId"]] = item
    for case_id, row in sorted(after.items(), key=lambda item: (item[1]["idtra"], item[0])):
        previous = before[case_id]
        plan = row.get("persistedPlan")
        expected = row.get("proposedPlan")
        legacy = previous.get("hasLegacyStages") or not previous["hasPlan"]
        attempt = attempted.get(case_id, {})
        change = changes.get(case_id, {})
        reasons = row["reasons"]
        if "RECONCILIATION_REQUIRED" in reasons and attempt.get("version") == row["version"]:
            reasons = attempt["reasons"] or reasons
        report.append({
            "idtra": row["idtra"], "caseId": case_id, "modalidad": row.get("modality"),
            "incoterm": row.get("incoterm"), "clasificacionLegacy": (
                "ETAPAS_LEGACY" if previous.get("hasLegacyStages") else
                "SIN_EJECUCION_DINAMICA" if legacy else "CON_EJECUCION_DINAMICA"
            ),
            "clasificacionAnterior": previous["finding"], "estado": row["caseStatus"],
            "pol": row.get("pol"), "poe": row.get("poe"), "podAnterior": previous.get("previousPod"),
            "podNormalizado": row.get("pod"), "planAnterior": previous.get("persistedPlan"),
            "planEsperado": expected, "planPersistido": plan,
            "resultado": row["result"], "reconciliado": case_id in changed,
            "motivos": reasons, "accion": row.get("resolutionAction"),
            "correccionDatos": change.get("dataCorrection"),
            "etapasLegacySustituidas": change.get("supersededLegacyStages") or [],
        })
    target = root / "reporte-expedientes.json"
    temporary = target.with_suffix(".tmp")
    temporary.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    temporary.replace(target)


def main():
    root, mode = Path(sys.argv[1]), sys.argv[2]
    environment = sys.argv[3] if len(sys.argv) > 3 else "staging"
    by_mode = os.getenv("DHOLE_ROUTING_BY_MODE") == "1"
    universal = os.getenv("DHOLE_ROUTING_UNIVERSAL") == "1"
    before, before_total = inventory(root, "before")
    applied_mode = mode in ("apply", "inspect")
    after, total = inventory(root, "verified") if applied_mode else (before, before_total)
    first, second = (applied(root, "before-applied"), applied(root, "after-applied")) if applied_mode else (set(), set())
    in_scope = {key: row for key, row in after.items() if row["result"] != "FUERA_DE_ALCANCE" or not by_mode}
    correct = {key for key, row in in_scope.items()
               if row["result"] in ("CORRECTO", "HISTORICO_CONSERVADO") and not row["reasons"]}
    errors = {key for key, row in after.items() if row["result"] == "ERROR"}
    omitted = max(total - len(after), len(before.keys() - after.keys()), 0)
    print(f"### Reconciliación de rutas en {environment} ({mode})")
    print(f"- Total de expedientes: {total}")
    print(f"- Inspeccionados: {len(after)}")
    print(f"- Corregidos y verificados: {len(correct & (first | second))}")
    print(f"- Ya correctos: {len(correct - first - second)}")
    if by_mode:
        print(f"- Expedientes terrestres y aéreos: {len(in_scope)}")
    print(f"- Pendientes: {len(in_scope) - len(correct) - len(errors)}")
    print(f"- Errores: {len(errors)}")
    print(f"- Omitidos: {omitted}")
    pending_reasons = Counter(reason.split(":", 1)[0] for key, row in in_scope.items()
                              if key not in correct for reason in row["reasons"])
    print(f"- Motivos de revisión: {dict(sorted(pending_reasons.items()))}")
    pending_statuses = Counter(row.get("caseStatus") or "SIN_ESTADO" for key, row in in_scope.items() if key not in correct)
    print(f"- Pendientes por estado: {dict(sorted(pending_statuses.items()))}")
    if environment == "production" and universal and not omitted:
        individual_report(root, before, after, first | second)
    if applied_mode:
        targets_ok = True
        if by_mode or universal:
            before_plans_path = root / "requested-plans-before.json"
            before_plans = json.loads(before_plans_path.read_text()) if before_plans_path.exists() else []
            after_plans = json.loads((root / "requested-plans.json").read_text())
            route = next((row.get("plan") for row in after_plans if row["idtra"] == "IDTRA13088"), None) or {}
            stages = route.get("Stages", [])
            targets_ok = (
                [stage["Kind"] for stage in stages] == ["ORIGIN", "TRANSVERSAL", "DESTINATION"]
                and [stage["Country"] for stage in stages] == ["CR", "SV", "SV"]
                and all(stage.get("TeamId") for stage in stages)
                and stages[-1]["LocationId"] == route.get("NormalizedPodId")
                and stages[-1]["PreviousStageId"] == stages[0]["Id"]
                and stages[1]["PreviousStageId"] is None
                and len(route.get("Segments", [])) == 1
                and all(seg["FromLocationId"] != seg["ToLocationId"] for seg in route["Segments"])
            )
            maritime_ok = [row for row in before_plans if row["idtra"] != "IDTRA13088"] == [
                row for row in after_plans if row["idtra"] != "IDTRA13088"
            ]
            print(f"- Plan persistido de IDTRA13088 verificado: {targets_ok}")
            if environment == "production" and by_mode:
                print(f"- Planes marítimos de referencia conservados: {maritime_ok}")
                targets_ok = targets_ok and maritime_ok
        if not by_mode:
            outcomes = verified_requested_routes(root, after)
            targets = sum(outcome["resultado"] == "verificado" for outcome in outcomes)
            targets_ok = targets_ok and targets == 2
            print(f"- Rutas objetivo verificadas en el plan persistido: {targets}/2")
            print(f"- Objetivo A: {outcomes[0]}. Objetivo B: {outcomes[1]}.")
        after_first, _ = inventory(root, "after")
        already_correct = {key for key, row in after_first.items()
                           if row["result"] in ("CORRECTO", "HISTORICO_CONSERVADO") and not row["reasons"]}
        print(f"- Cambios en segunda ejecución: {len(second)}")
        print(f"- Cambios en expedientes ya correctos en segunda ejecución: {len(second & already_correct)}")
        if mode == "apply" and (errors or omitted or second or (environment == "production" and not targets_ok)):
            raise SystemExit("Cobertura o idempotencia pendiente. Consulte la evidencia de la ejecución.")


if __name__ == "__main__":
    main()
