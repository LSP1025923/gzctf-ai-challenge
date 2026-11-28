#!/usr/bin/env python3
"""Privacy-minimized Squid CONNECT log collector for GZCTF AI risk signals."""

from __future__ import annotations

import argparse
import hashlib
import ipaddress
import json
import math
import os
import re
import signal
import sqlite3
import ssl
import sys
import time
import uuid
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable, Iterable
from urllib import error, parse, request


COLLECTOR_ID_PATTERN = re.compile(r"^[A-Za-z0-9._-]{1,64}$")
PROXY_USER_PATTERN = re.compile(r"^[A-Za-z0-9._@-]{1,128}$")
MAX_RESPONSE_BYTES = 64 * 1024


class ConfigError(ValueError):
    pass


class ApiError(RuntimeError):
    def __init__(self, code: str):
        super().__init__(code)
        self.code = code


class NoRedirectHandler(request.HTTPRedirectHandler):
    """Keep the bearer token on the configured origin by rejecting redirects."""

    def redirect_request(self, req, fp, code, msg, headers, newurl):  # noqa: ANN001
        return None


@dataclass(frozen=True)
class IdentityMapping:
    game_id: int
    participation_id: int
    user_id: str | None
    attribution_ambiguous: bool


@dataclass(frozen=True)
class CollectorConfig:
    base_url: str
    collector_id: str
    log_path: Path
    state_path: Path
    provider_domains: tuple[str, ...]
    mappings: dict[str, IdentityMapping]
    allow_insecure_http: bool = False
    start_at_end: bool = True
    batch_size: int = 50
    poll_seconds: float = 1.0
    request_timeout_seconds: float = 10.0
    max_attempts: int = 20
    retry_base_seconds: float = 2.0
    retry_max_seconds: float = 300.0
    max_lines_per_poll: int = 2000
    max_send_batches_per_poll: int = 10
    tls_ca_file: Path | None = None


@dataclass(frozen=True)
class SquidRecord:
    timestamp: float
    proxy_user: str
    destination_host: str
    destination_port: int
    bytes_received: int
    bytes_sent: int


@dataclass(frozen=True)
class QueuedEvent:
    event_id: str
    game_id: int
    payload: dict[str, Any]
    attempts: int


@dataclass(frozen=True)
class ScanResult:
    lines: int = 0
    queued: int = 0
    ignored: int = 0
    invalid: int = 0
    unmapped: int = 0


@dataclass(frozen=True)
class SendResult:
    sent: int = 0
    accepted: int = 0
    duplicates: int = 0
    ignored: int = 0
    rejected: int = 0
    conflicts: int = 0
    failed: int = 0


def _strict_object(value: Any, allowed: set[str], label: str) -> dict[str, Any]:
    if not isinstance(value, dict):
        raise ConfigError(f"{label} must be an object")
    unknown = set(value) - allowed
    if unknown:
        raise ConfigError(f"{label} has unknown fields: {', '.join(sorted(unknown))}")
    return value


def _bounded_int(value: Any, minimum: int, maximum: int, label: str) -> int:
    if isinstance(value, bool) or not isinstance(value, int) or not minimum <= value <= maximum:
        raise ConfigError(f"{label} must be between {minimum} and {maximum}")
    return value


def _bounded_float(value: Any, minimum: float, maximum: float, label: str) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ConfigError(f"{label} must be numeric")
    result = float(value)
    if not math.isfinite(result) or not minimum <= result <= maximum:
        raise ConfigError(f"{label} must be between {minimum} and {maximum}")
    return result


def _invalid_path(label: str) -> Path:
    raise ConfigError(f"{label} must be a path string")


def normalize_host(value: str) -> str | None:
    if not value or value != value.strip() or len(value) > 254:
        return None
    if any(ord(char) < 32 for char in value) or any(char in value for char in "/\\@:? #"):
        return None
    candidate = value[:-1] if value.endswith(".") else value
    if not candidate or ".." in candidate:
        return None
    try:
        labels = [label.encode("idna").decode("ascii").lower() for label in candidate.split(".")]
    except UnicodeError:
        return None
    if any(
        not label
        or len(label) > 63
        or label.startswith("-")
        or label.endswith("-")
        or not all(char.isascii() and (char.isalnum() or char == "-") for char in label)
        for label in labels
    ):
        return None
    host = ".".join(labels)
    if len(host) > 253:
        return None
    try:
        ipaddress.ip_address(host)
        return None
    except ValueError:
        return host


def host_matches(host: str, domain: str) -> bool:
    return host == domain or host.endswith("." + domain)


def load_config(path: Path) -> CollectorConfig:
    try:
        raw = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        raise ConfigError("configuration could not be loaded") from exc

    allowed = {
        "baseUrl", "collectorId", "logPath", "statePath", "providerDomains", "mappings",
        "allowInsecureHttp", "startAtEnd", "batchSize", "pollSeconds", "requestTimeoutSeconds",
        "maxAttempts", "retryBaseSeconds", "retryMaxSeconds", "maxLinesPerPoll",
        "maxSendBatchesPerPoll", "tlsCaFile",
    }
    root = _strict_object(raw, allowed, "configuration")
    required = {"baseUrl", "collectorId", "logPath", "statePath", "providerDomains", "mappings"}
    missing = required - set(root)
    if missing:
        raise ConfigError(f"configuration is missing: {', '.join(sorted(missing))}")

    collector_id = root["collectorId"]
    if not isinstance(collector_id, str) or not COLLECTOR_ID_PATTERN.fullmatch(collector_id):
        raise ConfigError("collectorId is invalid")

    allow_insecure = root.get("allowInsecureHttp", False)
    start_at_end = root.get("startAtEnd", True)
    if not isinstance(allow_insecure, bool) or not isinstance(start_at_end, bool):
        raise ConfigError("boolean configuration value is invalid")

    base_url = root["baseUrl"]
    if not isinstance(base_url, str):
        raise ConfigError("baseUrl must be a string")
    parsed_url = parse.urlsplit(base_url)
    if (
        parsed_url.scheme not in {"http", "https"}
        or not parsed_url.hostname
        or parsed_url.username
        or parsed_url.password
        or parsed_url.query
        or parsed_url.fragment
    ):
        raise ConfigError("baseUrl is invalid")
    if parsed_url.scheme == "http" and not allow_insecure:
        raise ConfigError("HTTP requires allowInsecureHttp=true")
    base_url = base_url.rstrip("/")

    domains_raw = root["providerDomains"]
    if not isinstance(domains_raw, list) or not domains_raw:
        raise ConfigError("providerDomains must be a non-empty array")
    domains: list[str] = []
    for item in domains_raw:
        if not isinstance(item, str) or (domain := normalize_host(item)) is None:
            raise ConfigError("providerDomains contains an invalid domain")
        if domain not in domains:
            domains.append(domain)

    if not isinstance(root["mappings"], dict):
        raise ConfigError("mappings must be an object")
    mappings_raw = root["mappings"]
    if not mappings_raw:
        raise ConfigError("mappings must not be empty")
    mappings: dict[str, IdentityMapping] = {}
    mapping_fields = {"gameId", "participationId", "userId", "attributionAmbiguous"}
    for proxy_user, mapping_value in mappings_raw.items():
        if not isinstance(proxy_user, str) or not PROXY_USER_PATTERN.fullmatch(proxy_user):
            raise ConfigError("mappings contains an invalid proxy username")
        mapping = _strict_object(mapping_value, mapping_fields, f"mapping {proxy_user}")
        if not {"gameId", "participationId"} <= set(mapping):
            raise ConfigError(f"mapping {proxy_user} is incomplete")
        game_id = _bounded_int(mapping["gameId"], 1, 2_147_483_647, "gameId")
        participation_id = _bounded_int(
            mapping["participationId"], 1, 2_147_483_647, "participationId"
        )
        user_id = mapping.get("userId")
        if user_id is not None:
            try:
                user_id = str(uuid.UUID(user_id))
            except (ValueError, TypeError, AttributeError) as exc:
                raise ConfigError(f"mapping {proxy_user} has an invalid userId") from exc
        ambiguous = mapping.get("attributionAmbiguous", user_id is None)
        if not isinstance(ambiguous, bool) or (ambiguous and user_id is not None):
            raise ConfigError(f"mapping {proxy_user} has inconsistent attribution")
        mappings[proxy_user] = IdentityMapping(game_id, participation_id, user_id, ambiguous)

    tls_ca_file = root.get("tlsCaFile")
    if tls_ca_file is not None and not isinstance(tls_ca_file, str):
        raise ConfigError("tlsCaFile must be a path")

    return CollectorConfig(
        base_url=base_url,
        collector_id=collector_id,
        log_path=Path(root["logPath"]) if isinstance(root["logPath"], str) else _invalid_path("logPath"),
        state_path=Path(root["statePath"]) if isinstance(root["statePath"], str) else _invalid_path("statePath"),
        provider_domains=tuple(domains),
        mappings=mappings,
        allow_insecure_http=allow_insecure,
        start_at_end=start_at_end,
        batch_size=_bounded_int(root.get("batchSize", 50), 1, 100, "batchSize"),
        poll_seconds=_bounded_float(root.get("pollSeconds", 1.0), 0.1, 60.0, "pollSeconds"),
        request_timeout_seconds=_bounded_float(
            root.get("requestTimeoutSeconds", 10.0), 1.0, 120.0, "requestTimeoutSeconds"
        ),
        max_attempts=_bounded_int(root.get("maxAttempts", 20), 1, 1000, "maxAttempts"),
        retry_base_seconds=_bounded_float(
            root.get("retryBaseSeconds", 2.0), 0.1, 3600.0, "retryBaseSeconds"
        ),
        retry_max_seconds=_bounded_float(
            root.get("retryMaxSeconds", 300.0), 1.0, 86400.0, "retryMaxSeconds"
        ),
        max_lines_per_poll=_bounded_int(
            root.get("maxLinesPerPoll", 2000), 1, 100_000, "maxLinesPerPoll"
        ),
        max_send_batches_per_poll=_bounded_int(
            root.get("maxSendBatchesPerPoll", 10), 1, 1000, "maxSendBatchesPerPoll"
        ),
        tls_ca_file=Path(tls_ca_file) if tls_ca_file else None,
    )


def parse_squid_line(line: str) -> SquidRecord | None:
    fields = line.strip().split()
    if len(fields) != 7:
        return None
    timestamp_raw, proxy_user, method, authority, status_raw, received_raw, sent_raw = fields
    if method != "CONNECT" or not PROXY_USER_PATTERN.fullmatch(proxy_user) or proxy_user == "-":
        return None
    try:
        timestamp = float(timestamp_raw)
        status = int(status_raw)
        bytes_received = int(received_raw)
        bytes_sent = int(sent_raw)
    except ValueError:
        return None
    if (
        not math.isfinite(timestamp)
        or timestamp <= 0
        or status < 200
        or status >= 300
        or bytes_received < 0
        or bytes_sent < 0
        or "://" in authority
        or "/" in authority
        or "@" in authority
    ):
        return None
    try:
        parsed = parse.urlsplit("//" + authority)
        port = parsed.port
    except ValueError:
        return None
    if not parsed.hostname or port is None or not 1 <= port <= 65535:
        return None
    host = normalize_host(parsed.hostname)
    if host is None:
        return None
    return SquidRecord(timestamp, proxy_user, host, port, bytes_received, bytes_sent)


class EventStore:
    def __init__(self, path: Path):
        path.parent.mkdir(parents=True, exist_ok=True)
        self.connection = sqlite3.connect(path, timeout=30.0)
        self.connection.row_factory = sqlite3.Row
        self.connection.execute("PRAGMA journal_mode=WAL")
        self.connection.execute("PRAGMA synchronous=FULL")
        self.connection.executescript(
            """
            CREATE TABLE IF NOT EXISTS metadata (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS events (
                event_id TEXT PRIMARY KEY,
                game_id INTEGER NOT NULL,
                payload_json TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                next_attempt REAL NOT NULL DEFAULT 0,
                state TEXT NOT NULL DEFAULT 'pending' CHECK(state IN ('pending', 'dead')),
                last_error_code TEXT,
                created_at REAL NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_events_due
                ON events(state, next_attempt, game_id, created_at);
            """
        )

    def close(self) -> None:
        self.connection.close()

    def get_cursor(self) -> tuple[str, int] | None:
        rows = dict(self.connection.execute(
            "SELECT key, value FROM metadata WHERE key IN ('log_identity', 'log_offset')"
        ).fetchall())
        if "log_identity" not in rows or "log_offset" not in rows:
            return None
        return rows["log_identity"], int(rows["log_offset"])

    def get_checkpoint(self) -> str | None:
        row = self.connection.execute(
            "SELECT value FROM metadata WHERE key = 'log_checkpoint'"
        ).fetchone()
        return row["value"] if row else None

    def commit_scan(
        self,
        identity: str,
        offset: int,
        events: Iterable[tuple[str, int, dict[str, Any]]],
        checkpoint: str | None = None,
    ) -> int:
        inserted = 0
        now = time.time()
        with self.connection:
            for event_id, game_id, payload in events:
                cursor = self.connection.execute(
                    """
                    INSERT OR IGNORE INTO events
                        (event_id, game_id, payload_json, attempts, next_attempt, state, created_at)
                    VALUES (?, ?, ?, 0, 0, 'pending', ?)
                    """,
                    (event_id, game_id, json.dumps(payload, separators=(",", ":"), sort_keys=True), now),
                )
                inserted += cursor.rowcount
            self.connection.executemany(
                "INSERT OR REPLACE INTO metadata(key, value) VALUES (?, ?)",
                (("log_identity", identity), ("log_offset", str(offset))),
            )
            if checkpoint is not None:
                self.connection.execute(
                    "INSERT OR REPLACE INTO metadata(key, value) VALUES ('log_checkpoint', ?)",
                    (checkpoint,),
                )
        return inserted

    def fetch_batch(self, now: float, limit: int) -> list[QueuedEvent]:
        game_row = self.connection.execute(
            """
            SELECT game_id FROM events
            WHERE state = 'pending' AND next_attempt <= ?
            ORDER BY created_at, event_id LIMIT 1
            """,
            (now,),
        ).fetchone()
        if game_row is None:
            return []
        rows = self.connection.execute(
            """
            SELECT event_id, game_id, payload_json, attempts FROM events
            WHERE state = 'pending' AND next_attempt <= ? AND game_id = ?
            ORDER BY created_at, event_id LIMIT ?
            """,
            (now, game_row["game_id"], limit),
        ).fetchall()
        return [
            QueuedEvent(row["event_id"], row["game_id"], json.loads(row["payload_json"]), row["attempts"])
            for row in rows
        ]

    def acknowledge(self, event_ids: Iterable[str]) -> None:
        with self.connection:
            self.connection.executemany("DELETE FROM events WHERE event_id = ?", ((item,) for item in event_ids))

    def fail(
        self,
        event_ids: Iterable[str],
        error_code: str,
        now: float,
        max_attempts: int,
        retry_base_seconds: float,
        retry_max_seconds: float,
    ) -> None:
        with self.connection:
            for event_id in event_ids:
                row = self.connection.execute(
                    "SELECT attempts FROM events WHERE event_id = ?", (event_id,)
                ).fetchone()
                if row is None:
                    continue
                attempts = row["attempts"] + 1
                if attempts >= max_attempts:
                    self.connection.execute(
                        "UPDATE events SET attempts = ?, state = 'dead', last_error_code = ? WHERE event_id = ?",
                        (attempts, error_code, event_id),
                    )
                else:
                    delay = min(retry_max_seconds, retry_base_seconds * (2 ** min(attempts - 1, 20)))
                    self.connection.execute(
                        """
                        UPDATE events SET attempts = ?, next_attempt = ?, last_error_code = ?
                        WHERE event_id = ?
                        """,
                        (attempts, now + delay, error_code, event_id),
                    )

    def counts(self) -> tuple[int, int]:
        rows = dict(self.connection.execute(
            "SELECT state, count(*) FROM events GROUP BY state"
        ).fetchall())
        return int(rows.get("pending", 0)), int(rows.get("dead", 0))

    def requeue_dead(self) -> int:
        with self.connection:
            cursor = self.connection.execute(
                """
                UPDATE events
                SET state = 'pending', attempts = 0, next_attempt = 0, last_error_code = NULL
                WHERE state = 'dead'
                """
            )
        return cursor.rowcount


class LogIngestor:
    def __init__(self, config: CollectorConfig, store: EventStore):
        self.config = config
        self.store = store

    def _checkpoint(self, offset: int) -> str:
        with self.config.log_path.open("rb") as source:
            start = max(0, offset - 256)
            source.seek(start)
            return hashlib.sha256(source.read(offset - start)).hexdigest()

    def scan_once(self) -> ScanResult:
        try:
            stat = self.config.log_path.stat()
        except FileNotFoundError:
            return ScanResult()
        identity = f"{stat.st_dev}:{stat.st_ino}"
        cursor = self.store.get_cursor()
        if cursor is None:
            offset = stat.st_size if self.config.start_at_end else 0
            self.store.commit_scan(identity, offset, [], self._checkpoint(offset))
            if self.config.start_at_end:
                return ScanResult()
        else:
            old_identity, offset = cursor
            checkpoint = self.store.get_checkpoint()
            changed_before_cursor = (
                checkpoint is not None
                and stat.st_size >= offset
                and checkpoint != self._checkpoint(offset)
            )
            if old_identity != identity or stat.st_size < offset or changed_before_cursor:
                offset = 0

        lines = queued = ignored = invalid = unmapped = 0
        events: list[tuple[str, int, dict[str, Any]]] = []
        final_offset = offset
        with self.config.log_path.open("rb") as source:
            source.seek(offset)
            while lines < self.config.max_lines_per_poll:
                line_start = source.tell()
                raw = source.readline()
                if not raw:
                    break
                if not raw.endswith(b"\n"):
                    break
                final_offset = source.tell()
                lines += 1
                try:
                    decoded = raw.decode("utf-8")
                except UnicodeDecodeError:
                    invalid += 1
                    continue
                record = parse_squid_line(decoded)
                if record is None:
                    invalid += 1
                    continue
                mapping = self.config.mappings.get(record.proxy_user)
                if mapping is None:
                    unmapped += 1
                    continue
                if not any(host_matches(record.destination_host, domain) for domain in self.config.provider_domains):
                    ignored += 1
                    continue
                digest = hashlib.sha256(raw).hexdigest()
                event_id = str(uuid.uuid5(
                    uuid.NAMESPACE_URL,
                    f"{self.config.collector_id}|{identity}|{line_start}|{digest}",
                ))
                observed = datetime.fromtimestamp(record.timestamp, timezone.utc).isoformat().replace("+00:00", "Z")
                payload = {
                    "eventId": event_id,
                    "participationId": mapping.participation_id,
                    "userId": mapping.user_id,
                    "observedAtUtc": observed,
                    "destinationHost": record.destination_host,
                    "protocol": "tls",
                    "destinationPort": record.destination_port,
                    "bytesSent": record.bytes_sent,
                    "bytesReceived": record.bytes_received,
                    "attributionAmbiguous": mapping.attribution_ambiguous,
                }
                events.append((event_id, mapping.game_id, payload))

        inserted = self.store.commit_scan(identity, final_offset, events, self._checkpoint(final_offset))
        queued += inserted
        return ScanResult(lines, queued, ignored, invalid, unmapped)


class ApiClient:
    def __init__(self, config: CollectorConfig, token: str):
        if not token or token.isspace():
            raise ConfigError("GZCTF_API_TOKEN is required")
        self.config = config
        self.token = token
        self.context = ssl.create_default_context(cafile=str(config.tls_ca_file) if config.tls_ca_file else None)
        self.opener = request.build_opener(
            request.ProxyHandler({}),
            request.HTTPHandler(),
            request.HTTPSHandler(context=self.context),
            NoRedirectHandler(),
        )

    def post(self, game_id: int, payloads: list[dict[str, Any]]) -> dict[str, int]:
        body = json.dumps(
            {"collectorId": self.config.collector_id, "events": payloads},
            separators=(",", ":"),
        ).encode("utf-8")
        endpoint = f"{self.config.base_url}/api/games/{game_id}/ai-risk/observations"
        message = request.Request(
            endpoint,
            data=body,
            method="POST",
            headers={
                "Authorization": f"Bearer {self.token}",
                "Content-Type": "application/json",
                "Accept": "application/json",
                "User-Agent": "gzctf-ai-risk-collector/1",
            },
        )
        try:
            with self.opener.open(
                message,
                timeout=self.config.request_timeout_seconds,
            ) as response:
                raw = response.read(MAX_RESPONSE_BYTES + 1)
        except error.HTTPError as exc:
            exc.close()
            raise ApiError(f"http_{exc.code}") from None
        except (error.URLError, TimeoutError, OSError, ssl.SSLError) as exc:
            raise ApiError(type(exc).__name__.lower()) from None
        if len(raw) > MAX_RESPONSE_BYTES:
            raise ApiError("response_too_large")
        try:
            result = json.loads(raw)
        except json.JSONDecodeError:
            raise ApiError("invalid_json") from None
        fields = ("accepted", "duplicates", "ignored", "rejected", "conflicts")
        if not isinstance(result, dict) or any(
            isinstance(result.get(field), bool) or not isinstance(result.get(field), int) or result[field] < 0
            for field in fields
        ):
            raise ApiError("invalid_response")
        if sum(result[field] for field in fields) != len(payloads):
            raise ApiError("response_count_mismatch")
        return {field: result[field] for field in fields}


class CollectorService:
    def __init__(
        self,
        config: CollectorConfig,
        store: EventStore,
        api_client: ApiClient,
        clock: Callable[[], float] = time.time,
    ):
        self.config = config
        self.store = store
        self.api_client = api_client
        self.clock = clock
        self.ingestor = LogIngestor(config, store)

    def send_once(self) -> SendResult:
        batch = self.store.fetch_batch(self.clock(), self.config.batch_size)
        if not batch:
            return SendResult()
        event_ids = [event.event_id for event in batch]
        try:
            result = self.api_client.post(batch[0].game_id, [event.payload for event in batch])
        except ApiError as exc:
            self.store.fail(
                event_ids,
                exc.code,
                self.clock(),
                self.config.max_attempts,
                self.config.retry_base_seconds,
                self.config.retry_max_seconds,
            )
            return SendResult(failed=len(batch))
        self.store.acknowledge(event_ids)
        return SendResult(sent=len(batch), **result)


def log_event(level: str, event: str, **fields: Any) -> None:
    record = {
        "timestamp": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "level": level,
        "event": event,
        **fields,
    }
    print(json.dumps(record, separators=(",", ":"), sort_keys=True), flush=True)


def _acquire_lock(path: Path):
    path.parent.mkdir(parents=True, exist_ok=True)
    handle = path.open("a+")
    try:
        import fcntl  # Linux production runtime; unavailable on Windows test hosts.

        fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
    except ImportError:
        pass
    except BlockingIOError as exc:
        handle.close()
        raise RuntimeError("another collector is using this state database") from exc
    return handle


def run(config: CollectorConfig, token: str, once: bool = False) -> int:
    lock_handle = _acquire_lock(config.state_path.with_suffix(config.state_path.suffix + ".lock"))
    store = EventStore(config.state_path)
    service = CollectorService(config, store, ApiClient(config, token))
    stopping = False

    def stop(_signum: int, _frame: Any) -> None:
        nonlocal stopping
        stopping = True

    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)
    log_event("info", "collector_started")
    try:
        while not stopping:
            try:
                scan = service.ingestor.scan_once()
                if scan.lines:
                    log_event(
                        "info", "log_scanned", lines=scan.lines, queued=scan.queued,
                        ignored=scan.ignored, invalid=scan.invalid, unmapped=scan.unmapped,
                    )
                aggregate = SendResult()
                for _ in range(config.max_send_batches_per_poll):
                    sent = service.send_once()
                    if not sent.sent and not sent.failed:
                        break
                    aggregate = SendResult(**{
                        field: getattr(aggregate, field) + getattr(sent, field)
                        for field in SendResult.__dataclass_fields__
                    })
                    if sent.failed:
                        break
                if aggregate.sent or aggregate.failed:
                    pending, dead = store.counts()
                    log_event(
                        "info" if not aggregate.failed else "warning",
                        "batch_processed",
                        **aggregate.__dict__,
                        pending=pending,
                        dead=dead,
                    )
            except (OSError, sqlite3.Error) as exc:
                log_event("error", "local_io_error", error_type=type(exc).__name__)
            if once:
                break
            time.sleep(config.poll_seconds)
    finally:
        store.close()
        lock_handle.close()
        log_event("info", "collector_stopped")
    return 0


def requeue_dead(config: CollectorConfig) -> int:
    lock_handle = _acquire_lock(config.state_path.with_suffix(config.state_path.suffix + ".lock"))
    store = EventStore(config.state_path)
    try:
        count = store.requeue_dead()
        log_event("info", "dead_events_requeued", count=count)
    finally:
        store.close()
        lock_handle.close()
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--config",
        type=Path,
        default=Path(os.environ.get("COLLECTOR_CONFIG", "/etc/gzctf-ai/config.json")),
    )
    parser.add_argument("--once", action="store_true")
    parser.add_argument(
        "--requeue-dead",
        action="store_true",
        help="move all dead-letter events back to the pending queue and exit",
    )
    args = parser.parse_args(argv)
    try:
        config = load_config(args.config)
        if args.requeue_dead:
            return requeue_dead(config)
        return run(config, os.environ.get("GZCTF_API_TOKEN", ""), args.once)
    except (ConfigError, RuntimeError) as exc:
        log_event("error", "startup_failed", error_type=type(exc).__name__)
        return 2


if __name__ == "__main__":
    sys.exit(main())
