# Verified backup and restoration — Operations persistence transition

**Do not merge or deploy based only on synthetic CI.** There must be a real, privately retained proof from the original database before any branch promotion. This utility is intended for a DBA-operated dedicated non-root Linux backup host with PostgreSQL 16 client/server binaries, Python 3, encrypted local space for the archive plus the restored cluster, and authorized source read access. Do not install or run it on the live database server without a reviewed resource and security plan. No data or credentials in GitHub, CI artifacts, chat, or shared directories. The backup records contain confidential data.

## Run on the dedicated host

1. Obtain a source role with CONNECT and read access to the complete database including sequences and tables; RLS must permit a complete backup (row_security=off makes omissions fail). Set a private 0600 libpq password file and require TLS/certificate verification for remote connections. Confirm available disk, WAL/backup policy, and the maintenance/low-traffic window; holding an exported MVCC snapshot can delay vacuum.
2. Check out the exact reviewed preparation commit on that host. Explicitly configure source `PGHOST`, `PGPORT`, `PGDATABASE`, `PGUSER`, `PGPASSFILE`, and `PGSSLMODE=verify-full` for remote access. Do not echo credentials or use a production tunnel for the restored clone.
3. Run:
   ```bash
   python3 scripts/operations_relational_backup_restore.py \
     --work-dir /secure/operations/restore_20261222 \
     --pg-bin /usr/lib/postgresql/16/bin \
     --acknowledge-dedicated-backup-host
   ```
   The output directory must not exist; all files are private. The utility starts a read-only repeatable-read source transaction, exports one snapshot, captures original Operations row digests and constraints, and runs pg_dump using that same snapshot. It creates an independent local PostgreSQL cluster with only a private Unix socket (no TCP), restores the **entire database** from the dump into `operations_clone_verified`, and compares every original Operations table count and row hash, plus constraint definitions. A partial or failed run stops; it does not overwrite a previous backup. The cluster is stopped before return. Preserve the archive, baseline and proof securely under the organization's backup policy.
4. The archive contains the source owner/ACL metadata; the isolated restore deliberately uses no-owner/no-privileges so this does not reproduce production role grants. Database locale/provider, cluster globals, roles, cross-database/external references and Storage binary integrity need independent verification. Do not treat this proof as proof of these objects. If extensions, policies or roles prevent restore, reproduce the prerequisites securely in the isolated cluster; never silently skip objects to pass. The script does not enable dual writes, apply EF or change the source database.
5. Only after success, start the private cluster using the same Unix socket with TCP disabled:
   ```bash
   ROOT=/secure/operations/restore_20261222
   /usr/lib/postgresql/16/bin/pg_ctl -D "$ROOT/pgdata" \
     -l "$ROOT/postgres.log" -o "-k $ROOT/socket -c listen_addresses='' -p 55432 -c unix_socket_permissions=0700" -w start
   unset PGPASSWORD PGPASSFILE PGSERVICE PGSERVICEFILE PGHOSTADDR PGOPTIONS PGSSLMODE
   export PGHOST="$ROOT/socket" PGPORT=55432 PGUSER=operations_clone_admin PGDATABASE=operations_clone_verified
   ```
   Apply the full reviewed EF chain without starting an API, worker, Redis or other integrations. The clone-only migrator uses the verified private socket and PostgreSQL system identifier/database OID, and refuses any unknown, legacy-pending or unapproved migration. Requires .NET 10 SDK and authorized repository NuGet restore access.
   `dotnet run --project tools/Dhole.Operations.CloneMigrator -c Release -- --work-dir "$ROOT" --acknowledge-isolated-restore`
   Do not substitute SQL slices from individual synthetic tests for the full EF migration chain.
6. Run the existing bounded backfill and evidence gate:
   ```bash
   python3 scripts/operations_relational_backfill.py --baseline "$ROOT/baseline.json" \
     --checkpoint "$ROOT/checkpoint.json" --area all --batch-size 100 --acknowledge-isolated-restore
   python3 scripts/operations_relational_evidence.py verify --baseline "$ROOT/baseline.json"
   ```
   Replay with a fresh private checkpoint and repeat evidence. Every partial, blocked, pending or stale record must be investigated locally without changing the original payload. Finish ACL/Storage/external references/API/rollback/load proof before promotion. Stop the clone with pg_ctl after testing. Retain all originals. 
   
CI uses a disposable synthetic database and checks the real dump/restore commands, the source snapshot comparison and file permissions. It is never a production backup.
