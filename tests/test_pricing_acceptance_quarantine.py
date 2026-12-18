"""Exercise actual worker and operator Lua against an isolated CI Redis."""
import json
import os
from pathlib import Path
import re
import socket
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[1]
WORKER = ROOT / "src/Dhole.Operations.Workers/Services/OperationsPricingAcceptanceInboxWorker.cs"
QUARANTINE = re.search(r'const string script = """\s*(.*?)\s*""";', WORKER.read_text(), re.S).group(1)
AUTO_REPLAY = re.search(r'const string replayScript = """\s*(.*?)\s*""";', WORKER.read_text(), re.S).group(1)
REPLAY = (ROOT / "scripts/replay_pricing_acceptance_quarantine.lua").read_text()


class RedisError(Exception):
    pass


class Redis:
    def __init__(self, port):
        self.socket = socket.create_connection(("127.0.0.1", port), timeout=5)
        self.reader = self.socket.makefile("rb")

    def read(self):
        line = self.reader.readline()
        if not line:
            raise EOFError("Redis disconnected")
        kind, data = line[:1], line[1:-2]
        if kind == b"-":
            raise RedisError(data.decode())
        if kind == b"+":
            return data.decode()
        if kind == b":":
            return int(data)
        size = int(data)
        if size == -1:
            return None
        if kind == b"$":
            value = self.reader.read(size)
            self.reader.read(2)
            return value.decode()
        if kind == b"*":
            return [self.read() for _ in range(size)]
        raise ValueError(line)

    def call(self, *args):
        parts = [str(arg).encode() for arg in args]
        self.socket.sendall(b"*%d\r\n" % len(parts) + b"".join(
            b"$%d\r\n" % len(part) + part + b"\r\n" for part in parts))
        return self.read()

    def close(self):
        self.reader.close()
        self.socket.close()


@unittest.skipUnless(os.getenv("DHOLE_TEST_REDIS_PORT"), "Requires isolated CI Redis")
class PricingAcceptanceQuarantineTest(unittest.TestCase):
    def setUp(self):
        self.redis = Redis(int(os.environ["DHOLE_TEST_REDIS_PORT"]))
        self.r = self.redis.call
        self.stream = "test:" + uuid.uuid4().hex
        self.group = "operations"
        self.dlq = self.stream + ":dlq"
        self.retry = self.stream + ":retry"
        self.marker = self.stream + ":replay"
        self.cursor = self.stream + ":cursor"
        self.r("XGROUP", "CREATE", self.stream, self.group, "0-0", "MKSTREAM")

    def tearDown(self):
        self.r("DEL", self.stream, self.dlq, self.retry, self.marker, self.cursor)
        self.redis.close()

    def add(self, event):
        return self.r("XADD", self.stream, "*", "header:source_service", "DholePricingService",
                      "header:event_id", event, "message_type", "pricing.quote.accepted.v1", "payload_json", '{"quote":"test"}')

    def quarantine(self, entry, reason):
        return self.r("EVAL", QUARANTINE, 3, self.stream, self.dlq, self.retry,
                      self.group, entry, reason, 1)

    def replay(self, entry, mode):
        return self.r("EVAL", REPLAY, 3, self.stream, self.dlq, self.marker, entry, mode)

    def test_conflict_is_quarantined_and_valid_entry_remains_processable(self):
        original_id = str(uuid.uuid4())
        bad = self.add(original_id)
        valid = self.add(str(uuid.uuid4()))
        self.r("XREADGROUP", "GROUP", self.group, "worker", "STREAMS", self.stream, ">")
        self.assertEqual(1, self.quarantine(bad, "CRM_IDENTITY_CONFLICT"))
        self.assertEqual(0, self.quarantine(bad, "CRM_IDENTITY_CONFLICT"))
        self.assertEqual(1, self.r("XPENDING", self.stream, self.group)[0])
        self.assertEqual(1, self.r("XACK", self.stream, self.group, valid))
        rows = self.r("XRANGE", self.dlq, "-", "+")
        self.assertEqual(1, len(rows))
        dlq_id, fields = rows[0]
        metadata = dict(zip(fields[::2], fields[1::2]))
        original = json.loads(metadata["original_fields_json"])
        self.assertEqual(original_id, dict(zip(original[::2], original[1::2]))["header:event_id"])
        self.assertEqual("WOULD_REPLAY", self.replay(dlq_id, "dry-run")[0])
        self.assertEqual(2, self.r("XLEN", self.stream))
        replay = self.replay(dlq_id, "apply")
        self.assertEqual("REPLAYED", replay[0])
        self.assertEqual(["ALREADY_REPLAYED", replay[1]], self.replay(dlq_id, "apply"))
        self.assertEqual(3, self.r("XLEN", self.stream))
        self.assertEqual(1, self.r("XLEN", self.dlq))

    def test_transient_quarantine_automatic_replay_is_once_only_and_preserves_event(self):
        valid = self.add(str(uuid.uuid4()))
        permanent = self.add(str(uuid.uuid4()))
        self.r("XREADGROUP", "GROUP", self.group, "worker", "STREAMS", self.stream, ">")
        self.assertEqual(1, self.quarantine(valid, "CRM_HTTP_503"))
        self.assertEqual(1, self.quarantine(permanent, "CRM_AUTHORIZATION_403"))
        keys = (self.stream, self.dlq, self.marker, self.cursor)
        self.assertEqual(1, self.r("EVAL", AUTO_REPLAY, 4, *keys, self.group))
        self.assertEqual(0, self.r("EVAL", AUTO_REPLAY, 4, *keys, self.group))
        self.r("DEL", self.cursor)  # restart/re-scan: durable marker remains
        self.assertEqual(0, self.r("EVAL", AUTO_REPLAY, 4, *keys, self.group))
        rows = self.r("XRANGE", self.stream, "-", "+")
        self.assertEqual(3, len(rows))
        self.assertEqual(rows[0][1], rows[-1][1])
        self.assertEqual(2, self.r("XLEN", self.dlq))

    def test_inactive_executive_replay_is_once_per_event_even_after_requarantine(self):
        event = str(uuid.uuid4())
        original = self.add(event)
        self.r("XREADGROUP", "GROUP", self.group, "worker", "STREAMS", self.stream, ">")
        self.assertEqual(1, self.quarantine(original, "CRM_EXECUTIVE_INACTIVE"))
        keys = (self.stream, self.dlq, self.marker, self.cursor)
        self.assertEqual(1, self.r("EVAL", AUTO_REPLAY, 4, *keys, self.group))
        replayed = self.r("XRANGE", self.stream, "-", "+")[-1][0]
        self.r("XREADGROUP", "GROUP", self.group, "worker", "STREAMS", self.stream, ">")
        self.assertEqual(1, self.quarantine(replayed, "CRM_EXECUTIVE_INACTIVE"))
        self.assertEqual(0, self.r("EVAL", AUTO_REPLAY, 4, *keys, self.group))
        self.r("DEL", self.cursor)
        self.assertEqual(0, self.r("EVAL", AUTO_REPLAY, 4, *keys, self.group))
        self.assertEqual(2, self.r("XLEN", self.stream))

    def test_no_ack_when_original_was_trimmed(self):
        entry = self.add(str(uuid.uuid4()))
        self.r("XREADGROUP", "GROUP", self.group, "worker", "STREAMS", self.stream, ">")
        self.r("XDEL", self.stream, entry)  # simulate pre-existing retention damage
        with self.assertRaises(RedisError):
            self.quarantine(entry, "CRM_AUTHORIZATION_403")
        self.assertEqual(1, self.r("XPENDING", self.stream, self.group)[0])
        self.assertEqual(0, self.r("XLEN", self.dlq))


if __name__ == "__main__":
    unittest.main()
