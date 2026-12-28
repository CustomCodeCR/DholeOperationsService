#!/usr/bin/env python3
"""Explicit, resumable backfill for a quiescent, isolated local restore only."""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import uuid

import operations_relational_evidence as evidence

FUNCTIONS = {
    area: "backfill_" + ("review" if area == "commercial_review" else area) + "_relational"
    for area in evidence.VIEWS
}

def checkpoint_save(path, data):
    # Local-only checkpoint; never put UUID cursors in GitHub, console or chat.
    with tempfile.NamedTemporaryFile(mode="w", dir=path.parent, encoding="utf-8", delete=False) as f:
        tmp = Path(f.name)
        json.dump(data, f, sort_keys=True)
        f.flush()
        os.fsync(f.fileno())
    try:
        os.replace(tmp, path)
    finally:
        tmp.unlink(missing_ok=True)

def run_batch(area, cursor, size, database):
    function = evidence.identifier(FUNCTIONS[area])
    after = "NULL::uuid" if cursor is None else "'" + str(uuid.UUID(cursor)) + "'::uuid"
    # Validate the actual server database again in the write transaction. The
    # CLI guard alone cannot protect against changes to the libpq target.
    sql = f"""BEGIN;
    SET LOCAL lock_timeout='2s';
    SET LOCAL statement_timeout='60s';
    DO $$ BEGIN IF current_database() <> '{database}'
      OR current_database() !~ '^operations_clone_[a-z0-9_]+$'
      THEN RAISE EXCEPTION 'Refusing unexpected restore target'; END IF; END $$;
    SELECT * FROM operations.{function}({after},{size}) ORDER BY 1;
    COMMIT;"""
    env = evidence.environment()
    env["PGOPTIONS"] += " -c default_transaction_read_only=off"
    result = subprocess.run(evidence.PSQL + ["-c", sql], env=env, check=True,
                            stdout=subprocess.PIPE, text=True)
    ids = [uuid.UUID(x) for x in result.stdout.splitlines() if x]
    if len(ids) > size or ids != sorted(set(ids)) or (cursor and ids and ids[0] <= uuid.UUID(cursor)):
        raise RuntimeError("Unexpected cursor ordering.")
    return ids

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True)
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--area", choices=["all", *FUNCTIONS], default="all")
    parser.add_argument("--batch-size", type=int, default=100)
    parser.add_argument("--max-batches", type=int, default=0, help="0 means complete all batches")
    parser.add_argument("--acknowledge-isolated-restore", action="store_true", required=True)
    args = parser.parse_args()
    if not 1 <= args.batch_size <= 1000 or args.max_batches < 0:
        parser.error("Invalid batch bounds.")
    if args.baseline.resolve() == args.checkpoint.resolve():
        parser.error("Baseline and checkpoint must be separate files.")
    evidence.guard()
    database = os.environ["PGDATABASE"]
    raw = args.baseline.read_bytes()
    baseline = json.loads(raw)
    expected = baseline["tables"]
    if baseline.get("format") != 1 or "operations_cases" not in expected:
        raise RuntimeError("Invalid pre-migration baseline.")
    identity = {"database":database,"oid":evidence.query("SELECT oid FROM pg_database WHERE datname=current_database()"),
                "host":os.environ["PGHOST"],"port":os.environ.get("PGPORT","5432"),
                "baseline_sha256":hashlib.sha256(raw).hexdigest()}
    areas = list(FUNCTIONS) if args.area == "all" else [args.area]
    with args.checkpoint.with_suffix(args.checkpoint.suffix+".lock").open("a") as lock:
        os.chmod(lock.name,0o600)
        fcntl.flock(lock,fcntl.LOCK_EX | fcntl.LOCK_NB)
        if evidence.digest(sorted(expected)) != expected:
            raise RuntimeError("Source changed since baseline; stop and investigate.")
        data = json.loads(args.checkpoint.read_text()) if args.checkpoint.exists() else {"identity":identity,"areas":{}}
        if data.get("identity") != identity:
            raise RuntimeError("Checkpoint belongs to a different restore or baseline.")
        batches=0
        for area in areas:
            state=data["areas"].setdefault(area,{"cursor":None,"done":False,"rows":0})
            while not state["done"]:
                if args.max_batches and batches >= args.max_batches:
                    print(json.dumps({"paused":True,"batches":batches}))
                    return 0
                ids=run_batch(area,state["cursor"],args.batch_size,database)
                batches+=1
                if ids:
                    state["cursor"]=str(ids[-1])
                    state["rows"]+=len(ids)
                else:
                    state["done"]=True
                checkpoint_save(args.checkpoint,data)
                print(json.dumps({"area":area,"rows":state["rows"],"done":state["done"]}),flush=True)
        if evidence.digest(sorted(expected)) != expected:
            raise RuntimeError("Original table contents changed; do not promote.")
        return 0

if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, RuntimeError, subprocess.CalledProcessError) as exc:
        print("Backfill stopped: "+type(exc).__name__,file=sys.stderr)
        sys.exit(1)
