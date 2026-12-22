"""Two real PostgreSQL sessions: historical backfill must wait for the writer."""
import os
import select
import subprocess
import time

CASE = "00000000-0000-0000-0000-000000000001"
PSQL = ["psql", "-X", "-qAt", "-v", "ON_ERROR_STOP=1"]

def query(sql):
    return subprocess.check_output(PSQL + ["-c", sql], text=True, timeout=10).strip()

query("UPDATE operations.opening_relational_settings SET dual_write=true")
writer = subprocess.Popen(PSQL, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, text=True, bufsize=1,
                          env=dict(os.environ, PGAPPNAME="opening-writer"))
backfill = None
try:
    writer.stdin.write("BEGIN;\nUPDATE operations.operations_cases "
                       "SET opening_data_json=jsonb_set(opening_data_json,'{pol}','\"concurrent\"'),"
                       f"version=version+1 WHERE id='{CASE}';\nSELECT 'LOCKED';\n")
    writer.stdin.flush()
    if not select.select([writer.stdout], [], [], 10)[0] or writer.stdout.readline().strip() != "LOCKED":
        raise RuntimeError("writer did not acquire source row lock")
    backfill = subprocess.Popen(PSQL + ["-c", "SELECT * FROM operations.backfill_opening_relational(NULL,10)"],
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                                 env=dict(os.environ, PGAPPNAME="opening-backfill"))
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        if query("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE application_name='opening-backfill' AND wait_event_type='Lock')") == "t":
            break
        if backfill.poll() is not None:
            raise RuntimeError("backfill finished without waiting for source row")
        time.sleep(.1)
    else:
        raise RuntimeError("backfill did not wait on writer")
    writer.stdin.write("COMMIT;\n\\q\n")
    writer.stdin.flush()
    if writer.wait(timeout=10):
        raise RuntimeError(writer.stderr.read())
    out, err = backfill.communicate(timeout=15)
    if backfill.returncode:
        raise RuntimeError(err)
    assert query(f"SELECT name FROM operations.operations_case_opening_routes WHERE case_id='{CASE}' AND role='pol'") == "concurrent"
    assert query(f"SELECT state FROM operations.opening_relational_reconciliation WHERE case_id='{CASE}'") == "matched"
    print("PASS: backfill waited on writer and projected committed latest payload")
finally:
    for proc in (writer, backfill):
        if proc is not None and proc.poll() is None:
            proc.kill()
            proc.wait(timeout=5)
