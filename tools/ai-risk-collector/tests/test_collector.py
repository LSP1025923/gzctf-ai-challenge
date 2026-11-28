from __future__ import annotations

import json
import sys
import tempfile
import threading
import unittest
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from collector import (  # noqa: E402
    ApiError,
    ApiClient,
    CollectorConfig,
    CollectorService,
    EventStore,
    IdentityMapping,
    LogIngestor,
    host_matches,
    load_config,
    normalize_host,
    parse_squid_line,
)


AI_LINE = "1763031600.123 team-1 CONNECT chat.openai.com:443 200 9216 1824\n"
AI_LINE_2 = "1763031601.456 team-1 CONNECT api.deepseek.com:443 200 1024 512\n"


def make_config(root: Path, **overrides) -> CollectorConfig:
    values = dict(
        base_url="https://ctf.example.test",
        collector_id="remote-proxy-01",
        log_path=root / "ai-connect.log",
        state_path=root / "state.db",
        provider_domains=("openai.com", "deepseek.com"),
        mappings={"team-1": IdentityMapping(7, 42, None, True)},
        start_at_end=False,
        batch_size=50,
        poll_seconds=0.1,
        request_timeout_seconds=1.0,
        max_attempts=3,
        retry_base_seconds=2.0,
        retry_max_seconds=30.0,
        max_lines_per_poll=100,
        max_send_batches_per_poll=10,
    )
    values.update(overrides)
    return CollectorConfig(**values)


class ParserTests(unittest.TestCase):
    def test_parses_successful_connect_without_url_content(self):
        record = parse_squid_line(AI_LINE)
        self.assertIsNotNone(record)
        self.assertEqual("team-1", record.proxy_user)
        self.assertEqual("chat.openai.com", record.destination_host)
        self.assertEqual(443, record.destination_port)
        self.assertEqual(9216, record.bytes_received)
        self.assertEqual(1824, record.bytes_sent)

    def test_rejects_non_connect_failed_and_malformed_records(self):
        self.assertIsNone(parse_squid_line("1763031600 team-1 GET example.com:443 200 1 2\n"))
        self.assertIsNone(parse_squid_line("1763031600 team-1 CONNECT example.com:443 407 1 2\n"))
        self.assertIsNone(parse_squid_line("1763031600 team-1 CONNECT https://example.com/x 200 1 2\n"))
        self.assertIsNone(parse_squid_line("not-a-time team-1 CONNECT example.com:443 200 1 2\n"))

    def test_domain_matching_uses_label_boundaries(self):
        self.assertTrue(host_matches("openai.com", "openai.com"))
        self.assertTrue(host_matches("chat.openai.com", "openai.com"))
        self.assertFalse(host_matches("notopenai.com", "openai.com"))
        self.assertFalse(host_matches("openai.com.example.org", "openai.com"))
        self.assertEqual("xn--bcher-kva.example", normalize_host("b\u00fccher.example"))


class DeploymentContractTests(unittest.TestCase):
    def test_squid_logs_only_successful_ai_connects_at_transaction_start(self):
        root = Path(__file__).resolve().parents[1]
        squid = (root / "squid.conf").read_text(encoding="ascii")
        self.assertIn("logfile_rotate 0", squid)
        self.assertIn("logformat gzctf_ai %tS %un %rm %ru %>Hs %<st %>st", squid)
        self.assertIn(
            "access_log stdio:/var/log/squid/ai-connect.log gzctf_ai CONNECT ai_provider successful_connect",
            squid,
        )
        self.assertIn("access_log none all", squid)

    def test_compose_binds_proxy_to_loopback(self):
        root = Path(__file__).resolve().parents[1]
        compose = (root / "compose.example.yml").read_text(encoding="utf-8")
        self.assertIn('"127.0.0.1:3128:3128"', compose)


class ConfigTests(unittest.TestCase):
    def test_loads_strict_mapping_and_canonicalizes_user_id(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            user_id = uuid.uuid4()
            config_path = root / "config.json"
            config_path.write_text(json.dumps({
                "baseUrl": "http://gzctf:8080",
                "collectorId": "proxy-1",
                "logPath": "/var/log/squid/ai-connect.log",
                "statePath": "/var/lib/gzctf-ai/state.db",
                "providerDomains": ["OpenAI.com", "openai.com"],
                "allowInsecureHttp": True,
                "mappings": {
                    "player-1": {
                        "gameId": 1,
                        "participationId": 2,
                        "userId": str(user_id).upper(),
                        "attributionAmbiguous": False,
                    }
                },
            }), encoding="utf-8")
            config = load_config(config_path)
            self.assertEqual(("openai.com",), config.provider_domains)
            self.assertEqual(str(user_id), config.mappings["player-1"].user_id)

    def test_rejects_http_without_explicit_opt_in(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            config_path = root / "config.json"
            config_path.write_text(json.dumps({
                "baseUrl": "http://gzctf:8080",
                "collectorId": "proxy-1",
                "logPath": "log",
                "statePath": "state",
                "providerDomains": ["openai.com"],
                "mappings": {"player-1": {"gameId": 1, "participationId": 2}},
            }), encoding="utf-8")
            with self.assertRaises(ValueError):
                load_config(config_path)


class IngestorTests(unittest.TestCase):
    def test_offset_queue_and_incomplete_line_survive_restart(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            config = make_config(root)
            config.log_path.write_text(
                AI_LINE
                + "1763031600.200 team-1 CONNECT example.org:443 200 4 3\n"
                + "1763031600.300 unknown CONNECT chat.openai.com:443 200 4 3\n"
                + "malformed\n",
                encoding="utf-8",
            )
            store = EventStore(config.state_path)
            result = LogIngestor(config, store).scan_once()
            self.assertEqual((4, 1, 1, 1, 1), (
                result.lines, result.queued, result.ignored, result.invalid, result.unmapped
            ))
            self.assertEqual((1, 0), store.counts())
            original_cursor = store.get_cursor()

            with config.log_path.open("a", encoding="utf-8") as target:
                target.write(AI_LINE_2.rstrip("\n"))
            partial = LogIngestor(config, store).scan_once()
            self.assertEqual(0, partial.lines)
            self.assertEqual(original_cursor, store.get_cursor())
            with config.log_path.open("a", encoding="utf-8") as target:
                target.write("\n")
            completed = LogIngestor(config, store).scan_once()
            self.assertEqual(1, completed.lines)
            self.assertEqual(1, completed.queued)
            self.assertEqual((2, 0), store.counts())
            store.close()

            reopened = EventStore(config.state_path)
            repeated = LogIngestor(config, reopened).scan_once()
            self.assertEqual(0, repeated.lines)
            self.assertEqual((2, 0), reopened.counts())
            reopened.close()

    def test_truncation_resets_offset_but_event_ids_remain_safe(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            config = make_config(root)
            config.log_path.write_text(AI_LINE, encoding="utf-8")
            store = EventStore(config.state_path)
            ingestor = LogIngestor(config, store)
            try:
                self.assertEqual(1, ingestor.scan_once().queued)
                config.log_path.write_text(AI_LINE_2, encoding="utf-8")
                self.assertEqual(1, ingestor.scan_once().queued)
                self.assertEqual((2, 0), store.counts())
            finally:
                store.close()


class FakeApi:
    def __init__(self, outcomes):
        self.outcomes = list(outcomes)
        self.calls = []

    def post(self, game_id, payloads):
        self.calls.append((game_id, payloads))
        outcome = self.outcomes.pop(0)
        if isinstance(outcome, Exception):
            raise outcome
        return outcome


class QueueTests(unittest.TestCase):
    @staticmethod
    def enqueue(store: EventStore, event_id: str, game_id: int) -> None:
        payload = {
            "eventId": event_id,
            "participationId": 1,
            "userId": None,
            "observedAtUtc": "2026-11-13T10:00:00Z",
            "destinationHost": "chat.openai.com",
            "protocol": "tls",
            "destinationPort": 443,
            "bytesSent": 1,
            "bytesReceived": 2,
            "attributionAmbiguous": True,
        }
        store.commit_scan("test", 0, [(event_id, game_id, payload)])

    def test_batches_are_separated_by_game_and_terminal_results_are_acked(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            config = make_config(root, batch_size=10)
            store = EventStore(config.state_path)
            first = str(uuid.uuid4())
            second = str(uuid.uuid4())
            self.enqueue(store, first, 7)
            self.enqueue(store, second, 8)
            api = FakeApi([
                {"accepted": 1, "duplicates": 0, "ignored": 0, "rejected": 0, "conflicts": 0},
                {"accepted": 0, "duplicates": 0, "ignored": 0, "rejected": 1, "conflicts": 0},
            ])
            service = CollectorService(config, store, api, clock=lambda: 100.0)
            self.assertEqual(1, service.send_once().sent)
            self.assertEqual(1, service.send_once().rejected)
            self.assertEqual({7, 8}, {call[0] for call in api.calls})
            self.assertEqual((0, 0), store.counts())
            store.close()

    def test_failed_batch_is_retried_then_acked_with_same_event_id(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            config = make_config(root)
            store = EventStore(config.state_path)
            event_id = str(uuid.uuid4())
            self.enqueue(store, event_id, 7)
            api = FakeApi([
                ApiError("http_503"),
                {"accepted": 0, "duplicates": 1, "ignored": 0, "rejected": 0, "conflicts": 0},
            ])
            now = [100.0]
            service = CollectorService(config, store, api, clock=lambda: now[0])
            self.assertEqual(1, service.send_once().failed)
            self.assertEqual((1, 0), store.counts())
            self.assertEqual(0, service.send_once().sent)
            now[0] = 102.0
            retry = service.send_once()
            self.assertEqual(1, retry.sent)
            self.assertEqual(1, retry.duplicates)
            self.assertEqual(event_id, api.calls[0][1][0]["eventId"])
            self.assertEqual(event_id, api.calls[1][1][0]["eventId"])
            self.assertEqual((0, 0), store.counts())
            store.close()

    def test_max_attempts_moves_event_to_dead_letter(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            config = make_config(root, max_attempts=2, retry_base_seconds=1.0)
            store = EventStore(config.state_path)
            self.enqueue(store, str(uuid.uuid4()), 7)
            api = FakeApi([ApiError("http_401"), ApiError("http_401")])
            now = [100.0]
            service = CollectorService(config, store, api, clock=lambda: now[0])
            service.send_once()
            now[0] = 101.0
            service.send_once()
            self.assertEqual((0, 1), store.counts())
            self.assertEqual(1, store.requeue_dead())
            self.assertEqual((1, 0), store.counts())
            event = store.fetch_batch(now[0], 1)[0]
            self.assertEqual(0, event.attempts)
            store.close()


class RedirectTests(unittest.TestCase):
    def test_api_client_rejects_redirect_without_forwarding_authorization(self):
        received_authorization = []

        class TargetHandler(BaseHTTPRequestHandler):
            def do_POST(self):
                received_authorization.append(self.headers.get("Authorization"))
                self.send_response(200)
                self.end_headers()
                self.wfile.write(b'{"accepted":1,"duplicates":0,"ignored":0,"rejected":0,"conflicts":0}')

            def log_message(self, _format, *args):
                pass

        target = ThreadingHTTPServer(("127.0.0.1", 0), TargetHandler)
        target_thread = threading.Thread(target=target.serve_forever, daemon=True)
        target_thread.start()

        target_url = f"http://127.0.0.1:{target.server_port}/capture"

        class RedirectHandler(BaseHTTPRequestHandler):
            def do_POST(self):
                self.send_response(307)
                self.send_header("Location", target_url)
                self.end_headers()

            def log_message(self, _format, *args):
                pass

        redirect = ThreadingHTTPServer(("127.0.0.1", 0), RedirectHandler)
        redirect_thread = threading.Thread(target=redirect.serve_forever, daemon=True)
        redirect_thread.start()
        try:
            with tempfile.TemporaryDirectory() as directory:
                config = make_config(
                    Path(directory),
                    base_url=f"http://127.0.0.1:{redirect.server_port}",
                    allow_insecure_http=True,
                )
                client = ApiClient(config, "secret-token")
                with self.assertRaisesRegex(ApiError, "http_307"):
                    client.post(7, [{"eventId": str(uuid.uuid4())}])
            self.assertEqual([], received_authorization)
        finally:
            redirect.shutdown()
            target.shutdown()
            redirect.server_close()
            target.server_close()


if __name__ == "__main__":
    unittest.main()
