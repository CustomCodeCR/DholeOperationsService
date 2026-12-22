#!/usr/bin/env python3
"""Read-only evidence for a quiescent, isolated local PostgreSQL restore.
No credentials, record values or individual row digests are persisted.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys

VIEWS = {
    "cargo": "cargo_relational_reconciliation",
    "opening": "opening_relational_reconciliation",
    "transit": "transit_relational_reconciliation",
    "destination": "destination_relational_reconciliation",
    "leg_destination": "leg_destination_relational_reconciliation",
    "equipment_weights": "equipment_weights_relational_reconciliation",
    "house_bill": "house_bill_relational_reconciliation",
    "road_draft": "road_draft_relational_reconciliation",
    "manual_draft": "manual_draft_relational_reconciliation",
    "commercial_review": "review_relational_reconciliation",
}
SOURCE_CARDINALITY = {
    "cargo": ("operations_cases", 1),
    "opening": ("operations_cases", 1),
    "transit": ("operations_case_stages", 1),
    "destination": ("operations_case_stages", 1),
    "leg_destination": ("operations_itinerary_legs", 2),
    "equipment_weights": ("operations_case_equipment_lines", 1),
    "house_bill": ("operations_house_bill_drafts", 1),
    "road_draft": ("operations_road_document_drafts", 1),
    "manual_draft": ("operations_manual_opening_drafts", 1),
    "commercial_review": ("operations_quote_discrepancy_reviews", 1),
}
IDENT = re.compile(r"[a-z][a-z0-9_]*\Z")
PSQL = ["psql", "-X", "-w", "-qAt", "-v", "ON_ERROR_STOP=1"]
GUARD = """SELECT CASE WHEN current_database() ~ '^operations_clone_[a-z0-9_]+$'
 AND current_setting('transaction_read_only')='on' THEN 'safe' ELSE 'refuse' END;"""
TABLES = """SELECT c.relname FROM pg_catalog.pg_class c
 JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
 WHERE n.nspname='operations' AND c.relkind IN ('r','p') ORDER BY c.relname;"""
# Do not take a snapshot from a database that already has the shadow migration.
SHADOWS = """SELECT EXISTS(SELECT 1 FROM information_schema.tables
 WHERE table_schema='operations' AND table_name LIKE '%relational_settings');"""

def environment():
    env = dict(os.environ)
    # Keep all sessions read-only and use a canonical representation for timestamps.
    env["PGOPTIONS"] = env.get("PGOPTIONS", "") + " -c default_transaction_read_only=on -c timezone=UTC -c DateStyle=ISO,YMD -c extra_float_digits=3"
    return env

def query(sql):
    r = subprocess.run(PSQL + ["-c", sql], env=environment(), check=True,
                       stdout=subprocess.PIPE, text=True)
    return r.stdout.strip()

def guard():
    # Explicit libpq target prevents a service file, address override or DSN
    # from silently redirecting the check. A loopback Docker port is supported.
    host = os.environ.get("PGHOST", "")
    if (host not in ("127.0.0.1", "::1") and not re.fullmatch(r"/[^,\s]+", host)) or os.environ.get("PGHOSTADDR") or os.environ.get("PGSERVICE"):
        raise RuntimeError("Refusing nonlocal or ambiguous libpq host.")
    if not re.fullmatch(r"operations_clone_[a-z0-9_]+", os.environ.get("PGDATABASE", "")):
        raise RuntimeError("Refusing unexpected database name.")
    if query(GUARD) != "safe":
        raise RuntimeError("Refusing: only a local operations_clone_* database in read-only mode is accepted.")

def identifier(name):
    if not isinstance(name, str) or not IDENT.fullmatch(name):
        raise ValueError("Unexpected table identifier.")
    return '"' + name + '"'

def digest(tables):
    # One repeatable-read snapshot for all source rows. Streaming sorted row hashes
    # avoids buffering records or aggregating entire tables in PostgreSQL.
    statements = ["BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;"]
    for table in tables:
        name = identifier(table)
        statements += [
            "SELECT 'table:" + table + "';",
            "SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM operations."
            + name + " t ORDER BY 1;",
        ]
    statements += ["COMMIT;"]
    hashes = {}
    current = None
    h = None
    count = 0
    proc = subprocess.Popen(PSQL, env=environment(), stdin=subprocess.PIPE,
                            stdout=subprocess.PIPE, text=True)
    try:
        proc.stdin.write("\n".join(statements))
        proc.stdin.close()
        for line in proc.stdout:
            line = line.rstrip("\n")
            if line.startswith("table:"):
                if current is not None:
                    hashes[current] = {"count": count, "sha256": h.hexdigest()}
                current = line[6:]
                if current not in tables or current in hashes:
                    raise RuntimeError("Unexpected table in digest stream.")
                h = hashlib.sha256()
                count = 0
            elif current is not None and re.fullmatch(r"[0-9a-f]{64}", line):
                h.update(bytes.fromhex(line))
                count += 1
            else:
                raise RuntimeError("Unexpected digest stream output.")
        if current is not None:
            hashes[current] = {"count": count, "sha256": h.hexdigest()}
        if proc.wait() != 0 or set(hashes) != set(tables):
            raise RuntimeError("Incomplete source digest.")
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait()
        proc.stdout.close()
    return hashes

def reconciliation():
    result = {}
    for area, view in VIEWS.items():
        rows = query("SELECT state,count(*) FROM operations." + identifier(view) + " GROUP BY state ORDER BY state;")
        result[area] = {state: int(count) for state, count in (row.split("|") for row in rows.splitlines())}
    return result

def validate_states(states):
    return all(set(x).issubset({"matched", "absent"}) for x in states.values())

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("mode", choices=["baseline", "verify"])
    p.add_argument("--baseline", type=Path, required=True)
    args = p.parse_args()
    guard()
    names = query(TABLES).splitlines()
    if args.mode == "baseline":
        if query(SHADOWS) != "f" or not names or "operations_cases" not in names:
            raise RuntimeError("Capture baseline on the restored pre-migration schema only.")
        report = {"format": 1, "tables": digest(names)}
        with args.baseline.open("x", encoding="utf-8") as f:
            json.dump(report, f, indent=2, sort_keys=True)
        print(json.dumps({"baseline_tables": len(names)}))
        return 0
    baseline = json.loads(args.baseline.read_text(encoding="utf-8"))
    if baseline.get("format") != 1 or "operations_cases" not in baseline.get("tables", {}):
        raise RuntimeError("Baseline is invalid.")
    expected = baseline["tables"]
    missing = set(expected) - set(names)
    actual = digest(sorted(set(expected) - missing))
    changed = sorted(name for name in expected if expected[name] != actual.get(name))
    states = reconciliation()
    cardinality_errors = sorted(
        area for area, (table, multiplier) in SOURCE_CARDINALITY.items()
        if table not in expected or sum(states[area].values()) != multiplier * expected[table]["count"]
    )
    ready = not changed and not cardinality_errors and validate_states(states)
    print(json.dumps({"compared_tables": len(actual), "changed_or_missing_tables": changed,
                      "states": states, "cardinality_errors": cardinality_errors, "source_and_projection_gate_passed": ready}, indent=2, sort_keys=True))
    return 0 if ready else 2

if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, RuntimeError, subprocess.CalledProcessError) as exc:
        print("Evidence check failed: " + type(exc).__name__, file=sys.stderr)
        sys.exit(1)

 AND current_setting('transaction_read_only')='on' THEN 'safe' ELSE 'refuse' END;"""
TABLES = """SELECT table_name FROM information_schema.tables
 WHERE table_schema='operations' AND table_type='BASE TABLE' ORDER BY table_name;"""
# Do not take a snapshot from a database that already has the shadow migration.
SHADOWS = """SELECT EXISTS(SELECT 1 FROM information_schema.tables
 WHERE table_schema='operations' AND table_name LIKE '%relational_settings');"""

def environment():
    env = dict(os.environ)
    # Keep all sessions read-only and use a canonical representation for timestamps.
    env["PGOPTIONS"] = env.get("PGOPTIONS", "") + " -c default_transaction_read_only=on -c timezone=UTC -c DateStyle=ISO,YMD -c extra_float_digits=3"
    return env

def query(sql):
    r = subprocess.run(PSQL + ["-c", sql], env=environment(), check=True,
                       stdout=subprocess.PIPE, text=True)
    return r.stdout.strip()

def guard():
    if query(GUARD) != "safe":
        raise RuntimeError("Refusing: only a local operations_clone_* database in read-only mode is accepted.")

def identifier(name):
    if not isinstance(name, str) or not IDENT.fullmatch(name):
        raise ValueError("Unexpected table identifier.")
    return '"' + name + '"'

def digest(tables):
    # One repeatable-read snapshot for all source rows. Streaming sorted row hashes
    # avoids buffering records or aggregating entire tables in PostgreSQL.
    statements = ["BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;"]
    for table in tables:
        name = identifier(table)
        statements += [
            "SELECT 'table:" + table + "';",
            "SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM operations."
            + name + " t ORDER BY 1;",
        ]
    statements += ["COMMIT;"]
    hashes = {}
    current = None
    h = None
    count = 0
    proc = subprocess.Popen(PSQL, env=environment(), stdin=subprocess.PIPE,
                            stdout=subprocess.PIPE, text=True)
    try:
        proc.stdin.write("\n".join(statements))
        proc.stdin.close()
        for line in proc.stdout:
            line = line.rstrip("\n")
            if line.startswith("table:"):
                if current is not None:
                    hashes[current] = {"count": count, "sha256": h.hexdigest()}
                current = line[6:]
                if current not in tables or current in hashes:
                    raise RuntimeError("Unexpected table in digest stream.")
                h = hashlib.sha256()
                count = 0
            elif current is not None and re.fullmatch(r"[0-9a-f]{64}", line):
                h.update(bytes.fromhex(line))
                count += 1
            else:
                raise RuntimeError("Unexpected digest stream output.")
        if current is not None:
            hashes[current] = {"count": count, "sha256": h.hexdigest()}
        if proc.wait() != 0 or set(hashes) != set(tables):
            raise RuntimeError("Incomplete source digest.")
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait()
        proc.stdout.close()
    return hashes

def reconciliation():
    result = {}
    for area, view in VIEWS.items():
        rows = query("SELECT state,count(*) FROM operations." + identifier(view) + " GROUP BY state ORDER BY state;")
        result[area] = {state: int(count) for state, count in (row.split("|") for row in rows.splitlines())}
    return result

def validate_states(states):
    return all(set(x).issubset({"matched", "absent"}) for x in states.values())

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("mode", choices=["baseline", "verify"])
    p.add_argument("--baseline", type=Path, required=True)
    args = p.parse_args()
    guard()
    names = query(TABLES).splitlines()
    if args.mode == "baseline":
        if query(SHADOWS) != "f" or not names or "operations_cases" not in names:
            raise RuntimeError("Capture baseline on the restored pre-migration schema only.")
        report = {"format": 1, "tables": digest(names)}
        with args.baseline.open("x", encoding="utf-8") as f:
            json.dump(report, f, indent=2, sort_keys=True)
        print(json.dumps({"baseline_tables": len(names)}))
        return 0
    baseline = json.loads(args.baseline.read_text(encoding="utf-8"))
    if baseline.get("format") != 1 or "operations_cases" not in baseline.get("tables", {}):
        raise RuntimeError("Baseline is invalid.")
    expected = baseline["tables"]
    missing = set(expected) - set(names)
    actual = digest(sorted(set(expected) - missing))
    changed = sorted(name for name in expected if expected[name] != actual.get(name))
    states = reconciliation()
    ready = not changed and validate_states(states)
    print(json.dumps({"compared_tables": len(actual), "changed_or_missing_tables": changed,
                      "states": states, "source_and_projection_gate_passed": ready}, indent=2, sort_keys=True))
    return 0 if ready else 2

if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, RuntimeError, subprocess.CalledProcessError) as exc:
        print("Evidence check failed: " + type(exc).__name__, file=sys.stderr)
        sys.exit(1)
