#!/usr/bin/env python3
"""Create a consistent private PostgreSQL 16 dump and prove its isolated restore.

Run as a non-root operator on a dedicated backup host. Source credentials are
provided through libpq (PGPASSFILE). Never upload the work directory to CI.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import sys

import operations_relational_evidence as evidence

SAFE_PATH = re.compile(r"/[A-Za-z0-9_./-]+\Z")
DB_NAME = re.compile(r"[A-Za-z0-9_][A-Za-z0-9_.-]*\Z")
SERVER = "SELECT current_setting('server_version_num')::int / 10000;"
CONSTRAINTS = """SELECT encode(sha256(convert_to(
    jsonb_build_array(c.relname,k.conname,k.contype,k.convalidated,pg_get_constraintdef(k.oid,true))::text,
    'UTF8')),'hex') FROM pg_constraint k JOIN pg_class c ON c.oid=k.conrelid
    JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='operations' ORDER BY 1;"""

def run(command, env, log, *, capture=False):
    r = subprocess.run(command, env=env, stdin=subprocess.DEVNULL,
                       stdout=subprocess.PIPE if capture else log, stderr=log,
                       check=True, text=True)
    return r.stdout.strip() if capture else None

def read(proc):
    line = proc.stdout.readline()
    if not line:
        raise RuntimeError("Snapshot session ended early.")
    return line.rstrip("\n")

def sql(proc, statement):
    proc.stdin.write(statement + "\n")
    proc.stdin.flush()

def sha(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()

def save_json(path, data):
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2, sort_keys=True)
        f.flush()
        os.fsync(f.fileno())

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--work-dir", type=Path, required=True,
                   help="New directory on a private, encrypted backup volume (must not exist)")
    p.add_argument("--pg-bin", type=Path, default=Path("/usr/lib/postgresql/16/bin"))
    p.add_argument("--acknowledge-dedicated-backup-host", required=True, action="store_true")
    args = p.parse_args()
    if os.geteuid() == 0:
        raise RuntimeError("Run as a dedicated non-root backup operator.")
    if not os.environ.get("PGHOST") or not os.environ.get("PGUSER") or not DB_NAME.fullmatch(os.environ.get("PGDATABASE", "")):
        raise RuntimeError("Explicit source PGHOST, PGUSER and PGDATABASE required.")
    if any(os.environ.get(k) for k in ("PGSERVICE", "PGHOSTADDR", "PGSERVICEFILE")):
        raise RuntimeError("Refusing ambiguous source connection.")
    if "," in os.environ["PGHOST"] or "," in os.environ.get("PGPORT", ""):
        raise RuntimeError("Refusing multi-host source connection.")
    root = args.work_dir.resolve()
    if not SAFE_PATH.fullmatch(str(root)):
        raise RuntimeError("Use a simple absolute private work path.")
    os.umask(0o077)
    root.mkdir(mode=0o700)
    sock = root / "socket"
    sock.mkdir(mode=0o700)
    if len(os.fsencode(sock)) > 85:
        raise RuntimeError("Backup path too long for a private Unix socket.")
    def tool(name):
        return str(args.pg_bin / name)
    psql = [tool("psql"), "-X", "-w", "-qAt", "-v", "ON_ERROR_STOP=1"]
    archive = root / "operations.dump"
    db = "operations_clone_verified"
    # Do not pass source credentials or libpq settings to the local cluster.
    local = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
    local.update(PGHOST=str(sock), PGPORT="55432", PGUSER="operations_clone_admin",
                 PGDATABASE=db, PGCONNECT_TIMEOUT="10")
    local_read = dict(local, PGOPTIONS="-c default_transaction_read_only=on -c timezone=UTC -c DateStyle=ISO,YMD -c extra_float_digits=3 -c row_security=off")
    source = evidence.environment()
    source["PGCONNECT_TIMEOUT"] = "10"
    data = root / "pgdata"
    started = False
    with (root / "private.log").open("x", encoding="utf-8") as log:
        for binary in ("psql", "pg_dump", "pg_restore", "initdb", "pg_ctl", "createdb"):
            if not re.search(r"\b16(?:\.|\b)", run([tool(binary), "--version"], local, log, capture=True)):
                raise RuntimeError("PostgreSQL 16 client/server binaries required.")
        proc = subprocess.Popen(psql, env=source, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                stderr=log, text=True, bufsize=1)
        try:
            sql(proc, "BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;")
            sql(proc, SERVER)
            if read(proc) != "16":
                raise RuntimeError("Expected PostgreSQL 16 source.")
            sql(proc, "SELECT pg_export_snapshot();")
            snapshot = read(proc)
            if not re.fullmatch(r"[0-9A-Fa-f-]+", snapshot):
                raise RuntimeError("Unexpected snapshot identifier.")
            sql(proc, evidence.SHADOWS)
            if read(proc) != "f":
                raise RuntimeError("Expected original pre-shadow source schema.")
            sql(proc, evidence.TABLES)
            sql(proc, "SELECT 'END_TABLES';")
            names = []
            while True:
                name = read(proc)
                if name == "END_TABLES":
                    break
                evidence.identifier(name)
                names.append(name)
            if "operations_cases" not in names or not all(t in names for t, _ in evidence.SOURCE_CARDINALITY.values()):
                raise RuntimeError("Incomplete Operations source schema.")
            # Capture FK/check/unique definitions from the same snapshot.
            sql(proc, CONSTRAINTS)
            sql(proc, "SELECT 'END_CONSTRAINTS';")
            constraints = []
            while True:
                line = read(proc)
                if line == "END_CONSTRAINTS":
                    break
                if not re.fullmatch(r"[0-9a-f]{64}", line):
                    raise RuntimeError("Unexpected constraint digest.")
                constraints.append(line)
            expected = evidence.digest(names, env=source, snapshot=snapshot, psql=psql, stderr=log)
            run([tool("pg_dump"), "-w", "--format=custom", "--snapshot="+snapshot,
                 "--file="+str(archive)], source, log)
            sql(proc, "ROLLBACK;")
            proc.stdin.close()
            if proc.wait() != 0:
                raise RuntimeError("Source snapshot failed.")
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait()
            proc.stdout.close()
        archive_hash = sha(archive)
        run([tool("pg_restore"), "--list", str(archive)], local, log)
        try:
            run([tool("initdb"), "-D", str(data), "-U", local["PGUSER"],
                 "--auth-local=trust", "--auth-host=reject", "--encoding=UTF8", "--no-locale"], local, log)
            opts = "-k " + shlex.quote(str(sock)) + " -c listen_addresses='' -p 55432 -c unix_socket_permissions=0700"
            run([tool("pg_ctl"), "-D", str(data), "-l", str(root / "postgres.log"),
                 "-o", opts, "-w", "start"], local, log)
            started = True
            run([tool("createdb"), "-w", "-T", "template0", db], local, log)
            run([tool("pg_restore"), "-w", "--exit-on-error", "--single-transaction",
                 "--no-owner", "--no-privileges", "--dbname="+db, str(archive)], local, log)
            actual_names = run(psql + ["-c", evidence.TABLES], local_read, log, capture=True).splitlines()
            actual = evidence.digest(actual_names, env=local_read, psql=psql, stderr=log)
            actual_constraints = run(psql + ["-c", CONSTRAINTS], local_read, log, capture=True).splitlines()
            if expected != actual or constraints != actual_constraints or sha(archive) != archive_hash:
                raise RuntimeError("Restore differs from original source snapshot.")
            identity = run(psql + ["-c", "SELECT system_identifier::text || '|' || (SELECT oid::text FROM pg_database WHERE datname=current_database()) FROM pg_control_system()"], local_read, log, capture=True).split("|")
            if len(identity) != 2 or not all(x.isdecimal() for x in identity):
                raise RuntimeError("Could not establish isolated cluster identity.")
            save_json(root / "baseline.json", {"format": 1, "tables": expected})
            save_json(root / "restore-proof.json", {"format": 1, "postgres_major":16,
                      "archive_sha256":archive_hash, "original_tables":len(expected),
                      "original_rows":sum(x["count"] for x in expected.values()),
                      "constraints":len(constraints), "source_snapshot_matches_restore":True,
                      "clone_database":db, "clone_system_identifier":identity[0], "clone_database_oid":identity[1], "acl_owner_parity_verified":False})
            print(json.dumps({"backup_restore_gate_passed":True, "original_tables":len(expected),
                              "original_rows":sum(x["count"] for x in expected.values())}))
        finally:
            if started:
                run([tool("pg_ctl"), "-D", str(data), "-m", "fast", "-w", "stop"], local, log)
    return 0

if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, RuntimeError, subprocess.CalledProcessError) as exc:
        print("Backup/restore stopped: " + type(exc).__name__ + ". Inspect private log locally; do not promote.", file=sys.stderr)
        sys.exit(1)
