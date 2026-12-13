from __future__ import annotations

import sqlite3
import tempfile
from dataclasses import dataclass
from pathlib import Path
from typing import Any


def as_float(value: str | None) -> float | None:
    if not value:
        return None
    try:
        number = float(value)
    except (ValueError, TypeError):
        return None
    return number if number >= 0 and number < 1e15 else None


def as_int(value: str | None) -> int | None:
    if not value:
        return None
    try:
        number = int(value, 0)
    except (ValueError, TypeError):
        try:
            number = int(float(value))
        except (ValueError, TypeError):
            return None
    return number if 0 <= number < 2**63 else None


def truthy(value: str | None) -> bool:
    return value is not None and value.strip().lower() not in {"", "0", "false", "no", "none"}


def tcp_flag_names(value: str | None) -> list[str]:
    flags = as_int(value)
    if flags is None:
        return []
    mapping = ((0x001, "FIN"), (0x002, "SYN"), (0x004, "RST"), (0x008, "PSH"),
               (0x010, "ACK"), (0x020, "URG"), (0x040, "ECE"), (0x080, "CWR"), (0x100, "NS"))
    return [label for bit, label in mapping if flags & bit]


def dns_rcode(value: str | None) -> str | None:
    code = as_int(value)
    if code is None:
        return None
    return {0: "NOERROR", 1: "FORMERR", 2: "SERVFAIL", 3: "NXDOMAIN", 4: "NOTIMP", 5: "REFUSED"}.get(code, f"RCODE_{code}")


def safe_http_content_type(value: str | None) -> str | None:
    if not value:
        return None
    media_type = value.split(";", 1)[0].strip().lower()
    allowed = {
        "video/mp4", "video/webm", "audio/mp4", "audio/mpeg", "application/octet-stream",
        "application/json", "application/xml", "text/xml", "text/plain", "text/html",
        "application/x-www-form-urlencoded", "application/grpc", "application/dns-message",
    }
    return media_type if media_type in allowed else "OTHER_CONTENT_TYPE"


def safe_range(value: str | None) -> str | None:
    if not value:
        return None
    value = value.strip()
    if len(value) > 160:
        return "RANGE_REDACTED"
    if __import__("re").fullmatch(r"bytes=\d*-(?:\d*)(?:,\s*\d*-(?:\d*))*", value, __import__("re").I):
        return value
    return "RANGE_REDACTED"


def safe_content_range(value: str | None) -> str | None:
    if not value:
        return None
    value = value.strip()
    if len(value) <= 100 and __import__("re").fullmatch(r"bytes\s+\d+-\d+/(?:\d+|\*)", value, __import__("re").I):
        return value
    return "CONTENT_RANGE_REDACTED"


@dataclass
class Flow:
    key: str
    proto: str
    src: str | None
    dst: str | None
    src_port: int | None
    dst_port: int | None
    stream_id: int | None
    service: str
    packets: int
    frame_bytes: int
    tcp_payload_bytes: int
    retransmissions: int
    duplicate_acks: int
    out_of_order: int
    lost_segments: int
    resets: int
    first_seconds: float
    last_seconds: float
    ack_rtt_total: float
    ack_rtt_samples: int
    retransmitted_payload_bytes: int = 0


class AggregateStore:
    """Disk-backed bounded-memory flow and throughput aggregation."""

    def __init__(self, bucket_seconds: float) -> None:
        self._file = tempfile.NamedTemporaryFile(prefix="pcap-to-llm-", suffix=".sqlite", delete=False)
        self.path = Path(self._file.name)
        self._file.close()
        self.db = sqlite3.connect(self.path)
        self.db.execute("PRAGMA journal_mode=OFF")
        self.db.execute("PRAGMA synchronous=OFF")
        self.db.execute("PRAGMA temp_store=FILE")
        self.bucket_seconds = float(bucket_seconds)
        self.db.executescript("""
            CREATE TABLE flows (
                flow_key TEXT PRIMARY KEY, proto TEXT NOT NULL, src TEXT, dst TEXT,
                src_port INTEGER, dst_port INTEGER, stream_id INTEGER, service TEXT NOT NULL,
                packets INTEGER NOT NULL, frame_bytes INTEGER NOT NULL, tcp_payload_bytes INTEGER NOT NULL,
                retransmissions INTEGER NOT NULL, duplicate_acks INTEGER NOT NULL, out_of_order INTEGER NOT NULL,
                lost_segments INTEGER NOT NULL, resets INTEGER NOT NULL, first_seconds REAL NOT NULL,
                last_seconds REAL NOT NULL, ack_rtt_total REAL NOT NULL, ack_rtt_samples INTEGER NOT NULL,
                retransmitted_payload_bytes INTEGER NOT NULL
            );
            CREATE TABLE buckets (bucket INTEGER PRIMARY KEY, frame_bytes INTEGER NOT NULL, payload_bytes INTEGER NOT NULL, packets INTEGER NOT NULL);
            CREATE TABLE detailed_buckets (
                bucket INTEGER NOT NULL, stream_key TEXT NOT NULL, service TEXT NOT NULL, direction TEXT NOT NULL,
                frame_bytes INTEGER NOT NULL, payload_bytes INTEGER NOT NULL, packets INTEGER NOT NULL,
                PRIMARY KEY(bucket, stream_key, service, direction)
            );
            CREATE INDEX detailed_buckets_stream ON detailed_buckets(stream_key, bucket);
            CREATE INDEX detailed_buckets_service ON detailed_buckets(service, bucket);
        """)
        self._updates = 0

    def add(self, flow: Flow, seconds: float, frame_bytes: int, stream_key: str = "", service: str = "UNKNOWN_SERVICE",
            direction: str = "unknown", payload_bytes: int = 0) -> None:
        self.db.execute("""
            INSERT INTO flows VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            ON CONFLICT(flow_key) DO UPDATE SET
                packets=packets+excluded.packets, frame_bytes=frame_bytes+excluded.frame_bytes,
                tcp_payload_bytes=tcp_payload_bytes+excluded.tcp_payload_bytes,
                retransmissions=retransmissions+excluded.retransmissions,
                duplicate_acks=duplicate_acks+excluded.duplicate_acks,
                out_of_order=out_of_order+excluded.out_of_order,
                lost_segments=lost_segments+excluded.lost_segments, resets=resets+excluded.resets,
                service=CASE WHEN excluded.service != 'UNKNOWN_SERVICE' THEN excluded.service ELSE service END,
                first_seconds=MIN(first_seconds, excluded.first_seconds),
                last_seconds=MAX(last_seconds, excluded.last_seconds),
                ack_rtt_total=ack_rtt_total+excluded.ack_rtt_total,
                ack_rtt_samples=ack_rtt_samples+excluded.ack_rtt_samples,
                retransmitted_payload_bytes=retransmitted_payload_bytes+excluded.retransmitted_payload_bytes
        """, (flow.key, flow.proto, flow.src, flow.dst, flow.src_port, flow.dst_port, flow.stream_id,
              flow.service, flow.packets, flow.frame_bytes, flow.tcp_payload_bytes, flow.retransmissions,
              flow.duplicate_acks, flow.out_of_order, flow.lost_segments, flow.resets, flow.first_seconds,
              flow.last_seconds, flow.ack_rtt_total, flow.ack_rtt_samples, flow.retransmitted_payload_bytes))
        bucket = int(seconds // self.bucket_seconds)
        self.db.execute("""
            INSERT INTO buckets VALUES (?, ?, ?, 1)
            ON CONFLICT(bucket) DO UPDATE SET frame_bytes=frame_bytes+excluded.frame_bytes,
                payload_bytes=payload_bytes+excluded.payload_bytes, packets=packets+1
        """, (bucket, frame_bytes, payload_bytes))
        self.db.execute("""
            INSERT INTO detailed_buckets VALUES (?, ?, ?, ?, ?, ?, 1)
            ON CONFLICT(bucket, stream_key, service, direction) DO UPDATE SET
                frame_bytes=frame_bytes+excluded.frame_bytes,
                payload_bytes=payload_bytes+excluded.payload_bytes,
                packets=packets+1
        """, (bucket, stream_key, service, direction, frame_bytes, payload_bytes))
        self._updates += 1
        if self._updates % 1000 == 0:
            self.db.commit()

    def flows(self, limit: int) -> list[Flow]:
        self.db.commit()
        rows = self.db.execute("SELECT * FROM flows ORDER BY frame_bytes DESC, packets DESC LIMIT ?", (limit,)).fetchall()
        return [Flow(*row) for row in rows]

    def flow_count(self) -> int:
        self.db.commit()
        return int(self.db.execute("SELECT COUNT(*) FROM flows").fetchone()[0])

    def tcp_stream_count(self) -> int:
        self.db.commit()
        return int(self.db.execute("SELECT COUNT(DISTINCT stream_id) FROM flows WHERE proto='TCP' AND stream_id IS NOT NULL").fetchone()[0])

    def service_summary(self) -> dict[str, dict[str, Any]]:
        self.db.commit()
        rows = self.db.execute("""SELECT service, direction, COUNT(DISTINCT stream_key), SUM(frame_bytes)
            FROM detailed_buckets WHERE stream_key != '' GROUP BY service, direction ORDER BY service, direction""").fetchall()
        result: dict[str, dict[str, Any]] = {}
        for service, direction, count, byte_count in rows:
            item = result.setdefault(service, {"flow_count": 0, "observed_frame_bytes": 0, "direction_hints": {}})
            item["flow_count"] += int(count)
            item["observed_frame_bytes"] += int(byte_count or 0)
            item["direction_hints"][direction] = {"flow_count": int(count), "observed_frame_bytes": int(byte_count or 0)}
        return result

    def throughput(self, max_points: int = 5000) -> tuple[list[dict[str, Any]], int]:
        self.db.commit()
        count = int(self.db.execute("SELECT COUNT(*) FROM buckets").fetchone()[0])
        multiplier = max(1, (count + max_points - 1) // max_points)
        interval = self.bucket_seconds * multiplier
        rows = self.db.execute("SELECT (bucket / ?) * ? AS grouped_bucket, SUM(frame_bytes), SUM(payload_bytes), SUM(packets) "
                               "FROM buckets GROUP BY grouped_bucket ORDER BY grouped_bucket", (multiplier, multiplier)).fetchall()
        points = [{"relative_seconds": bucket * self.bucket_seconds, "interval_seconds": interval,
                   "observed_frame_bytes": byte_count, "tcp_payload_bytes": payload_bytes, "packets": packets,
                   "observed_mib_per_second": round(byte_count / interval / (1024 * 1024), 6)}
                  for bucket, byte_count, payload_bytes, packets in rows]
        return points, multiplier

    def throughput_by_stream(self, max_rows: int = 10000) -> list[dict[str, Any]]:
        self.db.commit()
        streams = [row[0] for row in self.db.execute("SELECT stream_key FROM detailed_buckets WHERE stream_key != '' "
            "GROUP BY stream_key ORDER BY SUM(frame_bytes) DESC LIMIT 100").fetchall()]
        if not streams: return []
        per_stream_points = max(1, max_rows // len(streams))
        result: list[dict[str, Any]] = []
        for key in streams:
            count = int(self.db.execute("SELECT COUNT(*) FROM detailed_buckets WHERE stream_key=?", (key,)).fetchone()[0])
            multiplier = max(1, (count + per_stream_points - 1) // per_stream_points)
            rows = self.db.execute("SELECT (bucket / ?) * ? AS b, SUM(frame_bytes), SUM(payload_bytes), SUM(packets) "
                "FROM detailed_buckets WHERE stream_key=? GROUP BY b ORDER BY b", (multiplier, multiplier, key)).fetchall()
            for bucket, frames, payload, packets in rows:
                result.append({"stream_key": key, "relative_seconds": bucket*self.bucket_seconds,
                    "interval_seconds": multiplier*self.bucket_seconds, "observed_frame_bytes": frames,
                    "tcp_payload_bytes": payload, "packets": packets,
                    "observed_mib_per_second": round(frames/(multiplier*self.bucket_seconds)/(1024*1024), 6)})
        return result[:max_rows]

    def throughput_by_service(self, max_rows: int = 10000) -> list[dict[str, Any]]:
        self.db.commit()
        bucket_count = int(self.db.execute("SELECT COUNT(DISTINCT bucket) FROM detailed_buckets").fetchone()[0])
        pair_count = int(self.db.execute("SELECT COUNT(*) FROM (SELECT service, direction FROM detailed_buckets GROUP BY service, direction)").fetchone()[0])
        multiplier = max(1, (bucket_count * max(1, pair_count) + max_rows - 1) // max_rows)
        rows = self.db.execute("SELECT service, direction, (bucket / ?) * ? AS b, SUM(frame_bytes), SUM(payload_bytes), SUM(packets) "
            "FROM detailed_buckets GROUP BY service, direction, b ORDER BY service, direction, b", (multiplier, multiplier)).fetchall()
        return [{"service_category": service, "direction": direction, "relative_seconds": bucket*self.bucket_seconds,
                 "interval_seconds": multiplier*self.bucket_seconds, "observed_frame_bytes": frames,
                 "tcp_payload_bytes": payload, "packets": packets,
                 "observed_mib_per_second": round(frames/(multiplier*self.bucket_seconds)/(1024*1024), 6)}
                for service, direction, bucket, frames, payload, packets in rows]

    def payload_between(self, stream_key: str, start: float, end: float) -> int:
        self.db.commit()
        first = max(0, int(start // self.bucket_seconds))
        last = max(first, int(end // self.bucket_seconds))
        value = self.db.execute("SELECT COALESCE(SUM(payload_bytes),0) FROM detailed_buckets "
            "WHERE stream_key=? AND bucket BETWEEN ? AND ?", (stream_key, first, last)).fetchone()[0]
        return int(value or 0)

    def close(self) -> None:
        try:
            self.db.close()
        finally:
            try:
                self.path.unlink(missing_ok=True)
            except OSError:
                pass
