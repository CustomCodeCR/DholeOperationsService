#!/usr/bin/env python3
"""Direct staging-only additive migration using the existing PostgreSQL container."""
import hashlib
import json
import os
from pathlib import Path
import re
import signal
import subprocess
import sys
from datetime import datetime, timezone

import operations_relational_evidence as evidence

SHADOW_TABLES = [
    "cargo_relational_exceptions",
    "cargo_relational_settings",
    "destination_relational_exceptions",
    "destination_relational_settings",
    "equipment_weights_relational_exceptions",
    "equipment_weights_relational_settings",
    "house_bill_relational_exceptions",
    "house_bill_relational_settings",
    "leg_destination_relational_exceptions",
    "leg_destination_relational_settings",
    "manual_draft_relational_exceptions",
    "manual_draft_relational_settings",
    "opening_relational_settings",
    "operations_relational_authority_settings",
    "operations_case_cargo_details",
    "operations_case_cargo_lines",
    "operations_case_equipment_unit_weights",
    "operations_case_equipment_weight_headers",
    "operations_case_legacy_origin_details",
    "operations_case_legacy_origin_equipment",
    "operations_case_legacy_origin_shippers",
    "operations_case_opening_details",
    "operations_case_opening_extensions",
    "operations_case_opening_equipment_extensions",
    "operations_case_opening_equipment_conditions",
    "operations_case_opening_services",
    "operations_case_opening_references",
    "operations_case_opening_support_documents",
    "operations_case_opening_equipment",
    "operations_case_opening_invoice_references",
    "operations_case_opening_parties",
    "operations_case_opening_points",
    "operations_case_opening_routes",
    "operations_house_bill_draft_details",
    "operations_leg_destination_details",
    "operations_leg_destination_fields",
    "operations_manual_draft_details",
    "operations_manual_draft_documents",
    "operations_manual_draft_equipment",
    "operations_manual_draft_equipment_conditions",
    "operations_manual_draft_form",
    "operations_manual_draft_legacy_conditions",
    "operations_manual_draft_points",
    "operations_manual_draft_route",
    "operations_manual_draft_services",
    "operations_manual_draft_strings",
    "operations_road_draft_cargo_lines",
    "operations_road_draft_details",
    "operations_road_draft_ocr_sources",
    "operations_road_draft_review",
    "operations_stage_destination_headers",
    "operations_stage_destination_labels",
    "operations_stage_destination_scopes",
    "operations_stage_destination_taxes",
    "operations_stage_destination_units",
    "operations_stage_transit_details",
    "operations_stage_transit_observations",
    "operations_stage_transit_origin_review",
    "review_relational_cargo",
    "review_relational_catalog",
    "review_relational_confirmed_costs",
    "review_relational_cost",
    "review_relational_equipment",
    "review_relational_exceptions",
    "review_relational_headers",
    "review_relational_rows",
    "review_relational_settings",
    "review_relational_weights",
    "road_draft_relational_exceptions",
    "road_draft_relational_settings",
    "transit_relational_exceptions",
    "transit_relational_settings"
]
AREAS = {area: ("review" if area == "commercial_review" else area) for area in evidence.VIEWS}
MIGRATIONS = ["202612220950_OperationsRelationalCargoShadow","202612220951_OperationsRelationalOpeningShadow","202612220952_OperationsRelationalTransitShadow","202612220953_OperationsRelationalDestinationShadow","202612220954_OperationsRelationalDraftShadow","202612220955_OperationsRelationalReviewShadow","202612220956_OperationsRelationalCargoAuthority","202612220957_OperationsRelationalLegacyOrigin","202612221000_OperationsRelationalManualDraftForm","202612221001_OperationsRelationalOpeningExtensions","202612221002_OperationsRelationalAuthority","202612221003_OperationsRelationalOpeningWriterFields"]
READ_FLAGS = ("Cargo", "Opening", "Transit", "Destination", "Itinerary", "RoadDraft", "ManualDraft", "HouseBill", "Review")
IDENTITY_SQL = """SELECT system_identifier::text || '|' ||
  (SELECT oid::text FROM pg_database WHERE datname=current_database()) || '|' ||
  (current_setting('server_version_num')::int / 10000)::text FROM pg_control_system()"""
# PostgreSQL catalog/hash proof stays private. All emitted evidence is aggregate.
PGOPTIONS = "-c timezone=UTC -c DateStyle=ISO,YMD -c extra_float_digits=3 -c row_security=off"

def transaction_sql(tables, expected=None):
    qualified = ["operations." + evidence.identifier(t) for t in tables]
    if not qualified or not all(t in tables for t, _ in evidence.SOURCE_CARDINALITY.values()):
        raise RuntimeError("Required original tables missing.")
    statements = ["BEGIN;", "SET LOCAL lock_timeout='5s';",
                  "SET LOCAL statement_timeout='900s';",
                  "LOCK TABLE " + ", ".join(qualified) + " IN SHARE ROW EXCLUSIVE MODE;",
                  "CREATE TEMP TABLE original_hashes(table_name text, row_hash bytea) ON COMMIT DROP;",
                  "CREATE TEMP TABLE final_hashes(LIKE original_hashes) ON COMMIT DROP;"]
    def hashes(target):
        return [f"INSERT INTO {target} SELECT '{t}', sha256(convert_to(to_jsonb(x)::text,'UTF8')) FROM operations.{evidence.identifier(t)} x;" for t in tables]
    statements += hashes("original_hashes")
    if expected is not None:
        if set(expected)!=set(tables):
            raise RuntimeError("Backup source table identities changed.")
        for table in tables:
            meta=expected[table]
            count=meta["count"]
            digest=meta["sha256"]
            if not isinstance(count,int) or count<0 or not re.fullmatch(r"[0-9a-f]{64}",digest):
                raise RuntimeError("Invalid baseline digest.")
            statements.append(f"""DO $gate$ BEGIN
              IF (SELECT count(*) FROM original_hashes WHERE table_name='{table}') <> {count}
              OR (SELECT encode(sha256(decode(COALESCE(string_agg(encode(row_hash,'hex'),'' ORDER BY row_hash),''),'hex')),'hex') FROM original_hashes WHERE table_name='{table}') <> '{digest}'
              THEN RAISE EXCEPTION 'Source no longer matches backup: {table}'; END IF;
            END $gate$;""")
    for area, function in AREAS.items():
        statements.append(f"""DO $batch$ DECLARE cursor_id uuid; ids uuid[];
        BEGIN LOOP
          SELECT array_agg(x ORDER BY x) INTO ids FROM operations.backfill_{function}_relational(cursor_id,100) AS x;
          EXIT WHEN ids IS NULL;
          IF cardinality(ids)>100 OR (cursor_id IS NOT NULL AND ids[1]<=cursor_id)
             THEN RAISE EXCEPTION 'Invalid backfill cursor'; END IF;
          cursor_id=ids[cardinality(ids)];
        END LOOP; END $batch$;""")
        view = evidence.VIEWS[area]
        statements.append(f"SELECT '{area}',state,count(*) FROM operations.{view} GROUP BY state ORDER BY state;")
    statements += hashes("final_hashes")
    statements.append("""DO $gate$ BEGIN
      IF EXISTS((SELECT * FROM original_hashes EXCEPT ALL SELECT * FROM final_hashes)
        UNION ALL (SELECT * FROM final_hashes EXCEPT ALL SELECT * FROM original_hashes))
      THEN RAISE EXCEPTION 'Original row hashes differ'; END IF;
    END $gate$;""")
    # Report every project's state first, then gate. Partial/blocked/stale remains source-only.
    for area, (table, multiplier) in evidence.SOURCE_CARDINALITY.items():
        view = evidence.VIEWS[area]
        statements.append(f"""DO $gate$ BEGIN
          IF (SELECT count(*) FROM operations.{view}) <>
            {multiplier}*(SELECT count(*) FROM operations.{evidence.identifier(table)})
          OR EXISTS(SELECT 1 FROM operations.{view} WHERE state IS NULL OR state NOT IN ('matched','absent'))
          THEN RAISE EXCEPTION 'Reconciliation failed for {area}'; END IF;
        END $gate$;""")
    for area in AREAS.values():
        statements.append(f"UPDATE operations.{area}_relational_settings SET dual_write=true WHERE singleton;")
    statements += ["COMMIT;"]
    return "\n".join(statements)

def cmd(args, *, input=None, stdin=None, stdout=subprocess.PIPE, stderr=None, text=True):
    return subprocess.run(args, input=input, stdin=stdin, stdout=stdout, stderr=stderr,
                          text=text, check=True)

def key(envfile, name, default=None):
    matches = [x.split("=",1)[1].rstrip("\r") for x in envfile.read_text().splitlines() if x.startswith(name+"=")]
    if len(matches) > 1:
        raise RuntimeError("Duplicate environment key.")
    return (matches[0] if matches else default)

def save(path, data):
    with path.open("x", encoding="utf-8") as f:
        json.dump(data, f, sort_keys=True, indent=2)
        f.flush()
        os.fsync(f.fileno())

def archive_hash(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()

def activate_reads():
    with open(os.environ["GITHUB_ENV"],"a",encoding="utf-8") as f:
        for area in READ_FLAGS:
            f.write("OPERATIONS_RELATIONAL_"+re.sub(r"(?<!^)(?=[A-Z])","_",area).upper()+"_READ=true\n")

def main():
    if os.environ.get("GITHUB_REF") != "refs/heads/develop" or os.environ.get("COMPOSE_PROJECT") != "dhole-staging" or os.environ.get("DHOLE_NETWORK") != "dhole-staging":
        raise RuntimeError("Refusing any target except develop/staging.")
    if os.environ.get("GITHUB_EVENT_NAME") not in ("push","workflow_dispatch"):
        raise RuntimeError("Refusing non-deploy event.")
    envfile = Path(os.environ["DHOLE_ENV_FILE"])
    if envfile.name != ".env.staging":
        raise RuntimeError("Expected staging environment file.")
    database = key(envfile,"OPERATIONS_DB","dhole_operations")
    user = key(envfile,"POSTGRES_USER")
    if not re.fullmatch(r"[a-z][a-z0-9_]{0,62}",database or "") or not user:
        raise RuntimeError("Missing staging database identity.")
    def ids(project, service):
        return cmd(["docker","ps","-q","--filter",f"label=com.docker.compose.project={project}",
                    "--filter",f"label=com.docker.compose.service={service}"]).stdout.split()
    pg = ids("dhole-staging-infra","postgres")
    if len(pg) != 1:
        raise RuntimeError("Exactly one staging PostgreSQL container required.")
    pg = pg[0]
    docker = ["docker","exec","-i","-e","PGOPTIONS="+PGOPTIONS,pg]
    psql = docker + ["psql","-X","-w","-qAt","-v","ON_ERROR_STOP=1","-U",user,"-d",database]
    def query(sql, log=None):
        return cmd(psql+["-c",sql],stderr=log).stdout.strip()
    identity = query(IDENTITY_SQL).split("|")
    if len(identity)!=3 or not all(x.isdecimal() for x in identity) or identity[2] not in ("16","17"):
        raise RuntimeError("Expected staging PostgreSQL 16 or 17.")
    print("Verified staging PostgreSQL major: "+identity[2],flush=True)
    if query("SELECT current_database()") != database:
        raise RuntimeError("Database disagrees with staging configuration.")
    sh = set(SHADOW_TABLES)
    def originals(log):
        return sorted(set(query(evidence.TABLES,log).splitlines())-sh)
    def sessions(log):
        count=query("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND pid<>pg_backend_pid() AND backend_type='client backend'",log)
        print("Other staging client connections (not terminated): "+count,flush=True)
    os.umask(0o077)
    parent = Path.home()/".local/state/dhole-operations-backups"
    parent.mkdir(parents=True,exist_ok=True,mode=0o700)
    if parent.is_symlink() or parent.stat().st_mode & 0o077:
        raise RuntimeError("Backup directory must be private.")
    # A completed proof for this exact database permits subsequent normal staging deploys
    # without re-running the one-time historical migration or stopping services.
    for proof_path in parent.glob("*/migration-proof.json"):
        try:
            proof=json.loads(proof_path.read_text())
        except (OSError, ValueError):
            continue
        if proof.get("identity") != identity or proof.get("migrations") != MIGRATIONS or not proof.get("source_digest_matches"):
            continue
        applied=set(query('SELECT "MigrationId" FROM "__EFMigrationsHistory"').splitlines())
        if set(MIGRATIONS).issubset(applied) and all(query("SELECT dual_write FROM operations."+area+"_relational_settings WHERE singleton")=="t" for area in AREAS.values()):
            print("Previously verified direct staging migration; normal deployment, relational reads enabled with exact legacy fallback.")
            activate_reads()
            return 0
    root = parent/(datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")+"-"+os.environ["GITHUB_RUN_ID"]+"-"+os.environ.get("GITHUB_RUN_ATTEMPT","1"))
    root.mkdir(mode=0o700)
    print("Staging-only backup directory created (private).",flush=True)
    old = ids("dhole-staging","operations-api")+ids("dhole-staging","operations-workers")
    if len(old)!=2:
        raise RuntimeError("Expected running staging API and worker; refusing unknown topology.")
    # Pause only Operations. Other Dhole services and production are untouched.
    with (root/"private.log").open("x",encoding="utf-8") as log:
        stopped = False
        try:
            stopped = True
            cmd(["docker","stop","-t","30",*old],stdout=log,stderr=log)
            sessions(log)
            tables=originals(log)
            if not all(t in tables for t,_ in evidence.SOURCE_CARDINALITY.values()):
                raise RuntimeError("Incomplete source schema.")
            archive=root/"operations.dump"
            # A single exported read-only MVCC snapshot is shared by the source
            # evidence and pg_dump. Existing client sessions need not disconnect.
            proc=subprocess.Popen(psql,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=log,text=True,bufsize=1)
            try:
                proc.stdin.write("BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;\nSELECT pg_export_snapshot();\n")
                proc.stdin.flush()
                snapshot=proc.stdout.readline().strip()
                if not re.fullmatch(r"[0-9A-Fa-f-]+",snapshot):
                    raise RuntimeError("Could not export staging backup snapshot.")
                expected=evidence.digest(tables,psql=psql,snapshot=snapshot,stderr=log)
                save(root/"baseline.json",{"format":1,"tables":expected})
                with archive.open("xb") as f:
                    cmd(docker+["pg_dump","-w","-Fc","--snapshot="+snapshot,"-U",user,"-d",database],
                        stdout=f,stderr=log,text=False)
                    f.flush()
                    os.fsync(f.fileno())
                proc.stdin.write("ROLLBACK;\n")
                proc.stdin.close()
                if proc.wait()!=0:
                    raise RuntimeError("Backup snapshot session failed.")
            finally:
                if proc.poll() is None:
                    proc.kill()
                    proc.wait()
                proc.stdout.close()
            if archive.stat().st_size==0:
                raise RuntimeError("Empty backup.")
            checksum=archive_hash(archive)
            with archive.open("rb") as f:
                cmd(docker+["pg_restore","--list"],stdin=f,stdout=log,stderr=log,text=False)
            with archive.open("rb") as f:
                cmd(docker+["pg_restore","--exit-on-error","--file=/dev/null"],stdin=f,stdout=log,stderr=log,text=False)
            if archive_hash(archive)!=checksum or evidence.digest(tables,psql=psql,stderr=log)!=expected:
                raise RuntimeError("Backup or source changed during paused backup.")
            # Restore to a uniquely named temporary logical database on the existing staging
            # instance. No VM, cluster, service or external transfer. Never target the source.
            clone="operations_restore_"+os.environ["GITHUB_RUN_ID"]+"_"+os.environ.get("GITHUB_RUN_ATTEMPT","1")
            if not re.fullmatch(r"operations_restore_[0-9]+_[0-9]+",clone) or clone==database or len(clone)>63:
                raise RuntimeError("Unsafe temporary restore database name.")
            created=False
            try:
                cmd(docker+["createdb","-w","-U",user,"--template=template0",clone],stdout=log,stderr=log)
                created=True
                with archive.open("rb") as src:
                    cmd(docker+["pg_restore","-w","-U",user,"-d",clone,"--exit-on-error","--single-transaction","--no-owner","--no-privileges"],stdin=src,stdout=log,stderr=log,text=False)
                clone_psql=docker+["psql","-X","-w","-qAt","-v","ON_ERROR_STOP=1","-U",user,"-d",clone]
                if cmd(clone_psql+["-c","SELECT current_database()"],stderr=log).stdout.strip()!=clone:
                    raise RuntimeError("Restore identity mismatch.")
                if evidence.digest(tables,psql=clone_psql,stderr=log)!=expected:
                    raise RuntimeError("Temporary restored database differs from backup source.")
                print("Temporary PostgreSQL restore verified: original row hashes and cardinality identical.",flush=True)
            finally:
                if created:
                    cmd(docker+["dropdb","-w","-U",user,clone],stdout=log,stderr=log)
            save(root/"backup-proof.json",{"sha256":checksum,"bytes":archive.stat().st_size,
                "original_tables":len(tables),"original_rows":sum(x["count"] for x in expected.values()),
                "archive_verified_readable":True,"restore_tested":True})
            print(json.dumps({"backup_verified":True,"bytes":archive.stat().st_size,"original_tables":len(tables),
                              "original_rows":sum(x["count"] for x in expected.values())}),flush=True)
            sessions(log)
            compose=["docker","compose","--env-file",str(envfile),"-f",os.environ["COMPOSE_BASE"],"-f",os.environ["COMPOSE_OPERATIONS"],"-p","dhole-staging"]
            # The new verified image is already loaded. Only a command, no additional database or service.
            cmd(compose+["run","--rm","--no-deps","--pull","never","-e","OPERATIONS_MIGRATION_TARGET=dhole-staging",
                         "-e","OPERATIONS_MIGRATION_SYSTEM_ID="+identity[0],
                         "-e","OPERATIONS_MIGRATION_DATABASE_OID="+identity[1],
                         "-e","OPERATIONS_MIGRATION_POSTGRES_MAJOR="+identity[2],
                         "-e","OPERATIONS_MIGRATION_DATABASE="+database,
                         "operations-api","--operations-staging-migrate-only"],stdout=log,stderr=log)
            sessions(log)
            if query(IDENTITY_SQL,log).split("|")!=identity or originals(log)!=tables or evidence.digest(tables,psql=psql,stderr=log)!=expected:
                raise RuntimeError("Source rows changed during additive migration.")
            print("Additive EF migration verified; starting direct transactional backfill.",flush=True)
            result=subprocess.run(psql,input=transaction_sql(tables,expected),stdout=subprocess.PIPE,stderr=log,text=True)
            # Only known aggregate query lines are allowed into the workflow logs.
            for line in result.stdout.splitlines():
                if re.fullmatch(r"[a-z_]+\|[a-z_]+\|[0-9]+",line):
                    print(line,flush=True)
            if result.returncode:
                raise RuntimeError("Backfill or reconciliation failed; transaction rolled back.")
            sessions(log)
            # All original rows were compared to the exported backup snapshot and
            # rechecked within the locked transaction before dual-write activation.
            # Additional clients may make legitimate writes after COMMIT; do not
            # confuse those with migration data loss or overwrite them.
            save(root/"migration-proof.json",{"source_digest_matches":True,"all_projections_matched_or_absent":True,"identity":identity,"migrations":MIGRATIONS,
                 "original_tables":len(tables),"original_rows":sum(x["count"] for x in expected.values())})
            print(json.dumps({"source_and_projection_gate_passed":True,"original_tables":len(tables),
                              "original_rows":sum(x["count"] for x in expected.values())}),flush=True)
        finally:
            if stopped:
                cmd(["docker","start",*old],stdout=log,stderr=log)
    # New APIs may read exact projections; the cargo write pilot remains off pending
    # authenticated operational write verification. All writes dual-project in DB.
    activate_reads()
    return 0

if __name__=="__main__":
    def interrupted(_signum, _frame):
        raise RuntimeError("Deployment interrupted.")
    signal.signal(signal.SIGTERM, interrupted)
    try:
        sys.exit(main())
    except RuntimeError as exc:
        print("Staging relational migration stopped: "+str(exc),file=sys.stderr)
        sys.exit(1)
    except (OSError,ValueError,KeyError,subprocess.CalledProcessError) as exc:
        print("Staging relational migration stopped: "+type(exc).__name__+". Inspect aggregate output and private log.",file=sys.stderr)
        sys.exit(1)
