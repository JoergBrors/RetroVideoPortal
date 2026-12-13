from __future__ import annotations

import hashlib
import ipaddress
import json
import re
from collections import Counter, defaultdict, deque
from pathlib import Path
from typing import Any
from urllib.parse import parse_qs, urlsplit

from .statistics import as_int, safe_content_range, safe_range, truthy


class ServiceClassifier:
    """Classifies streams from configured ports, DNS and visible TLS/HTTP names."""

    def __init__(self, config_path: Path):
        raw = json.loads(config_path.read_text(encoding="utf-8")) if config_path.is_file() else {}
        self.ports = raw.get("ports", {}) if isinstance(raw, dict) else {}
        self.suffixes = raw.get("host_suffixes", {}) if isinstance(raw, dict) else {}
        self.address_services: dict[str, tuple[str, str]] = {}
        self.stream_services: dict[int, tuple[str, str]] = {}

    @staticmethod
    def _valid_ip(value: str | None) -> ipaddress._BaseAddress | None:
        try:
            return ipaddress.ip_address(value) if value else None
        except ValueError:
            return None

    def observe_dns(self, hostname: str | None, addresses: list[str]) -> None:
        service, evidence = self._from_host(hostname)
        if service.startswith("UNKNOWN_"):
            return
        for value in addresses:
            ip = self._valid_ip(value.strip())
            if ip:
                # Only the category and reason persist in memory; raw names are not retained.
                self.address_services[str(ip)] = (service, evidence)

    def _from_host(self, hostname: str | None) -> tuple[str, str]:
        host = (hostname or "").lower().strip().rstrip(".")
        for suffix, category in self.suffixes.items():
            if host.endswith(str(suffix).lower()):
                return str(category), "DNS/TLS/HTTP host suffix"
        return "UNKNOWN_SERVICE", "no host match"

    def classify(self, stream_id: int | None, hostname: str | None, src: str | None, dst: str | None,
                 sport: int | None, dport: int | None, protocol: str) -> tuple[str, str, str]:
        host_service, evidence = self._from_host(hostname)
        category = host_service
        if category == "UNKNOWN_SERVICE":
            for endpoint in (dst, src):
                if endpoint in self.address_services:
                    category, evidence = self.address_services[endpoint]
                    break
        if category == "UNKNOWN_SERVICE":
            ports = self.ports
            endpoints = {sport, dport}
            if protocol in {"TCP", "UDP"} and 53 in endpoints:
                category, evidence = "DNS_SERVICE", "port 53 (heuristic)"
            else:
                for setting, service in (("azurite_blob", "LOCAL_AZURITE_BLOB"),
                                         ("azurite_table", "LOCAL_AZURITE_TABLE"),
                                         ("azurite_queue", "LOCAL_AZURITE_QUEUE"),
                                         ("portal", "LOCAL_PORTAL")):
                    if endpoints.intersection(int(x) for x in ports.get(setting, [])):
                        category, evidence = service, "configured local port (heuristic)"
                        break
                if category == "UNKNOWN_SERVICE":
                    ip_addresses = [self._valid_ip(x) for x in (src, dst)]
                    local = any(x and (x.is_loopback or x.is_private or x.is_link_local) for x in ip_addresses)
                    if local and endpoints.intersection(int(x) for x in ports.get("portal", [])):
                        category, evidence = "LOCAL_PORTAL", "private/loopback address and configured portal port"
                    elif 80 in endpoints or 8080 in endpoints:
                        category, evidence = "UNKNOWN_HTTP_SERVICE", "HTTP port heuristic"
                    elif 443 in endpoints or 8443 in endpoints:
                        category, evidence = "UNKNOWN_HTTPS_SERVICE", "HTTPS port heuristic"
        if category == "UNKNOWN_SERVICE" and stream_id is not None and stream_id in self.stream_services:
            category, evidence = self.stream_services[stream_id]
        elif category != "UNKNOWN_SERVICE" and stream_id is not None:
            previous = self.stream_services.get(stream_id)
            if previous is None or previous[0].startswith("UNKNOWN_") or evidence.startswith("DNS/TLS/HTTP"):
                self.stream_services[stream_id] = (category, evidence)
        direction = "unknown"
        if category != "UNKNOWN_SERVICE":
            ports = self.ports
            server_ports = {int(x) for values in ports.values() if isinstance(values, list) for x in values}
            server_ports.update({53, 80, 443, 8443})
            if dport in server_ports and sport not in server_ports:
                direction = "client_to_service"
            elif sport in server_ports and dport not in server_ports:
                direction = "service_to_client"
            elif evidence.startswith("DNS/TLS/HTTP"):
                # Visible client SNI/Host normally appears in the client request direction.
                direction = "client_to_service"
        return category, evidence, direction

    def direction_hint(self, source_port: int | None, destination_port: int | None) -> str:
        server_ports = {int(x) for values in self.ports.values() if isinstance(values, list) for x in values}
        server_ports.update({53, 80, 443, 8443})
        if destination_port in server_ports and source_port not in server_ports:
            return "client_to_service"
        if source_port in server_ports and destination_port not in server_ports:
            return "service_to_client"
        return "unknown"


class TCPWindowAnalyzer:
    def __init__(self, max_events: int = 100_000):
        self.max_events = max_events
        self.stats: dict[str, dict[str, Any]] = {}
        self.active: dict[str, dict[str, Any]] = {}
        self.phases: list[dict[str, Any]] = []
        self.events: list[dict[str, Any]] = []
        self.omitted_events = 0

    @staticmethod
    def _key(stream_id: int | None, src: str | None, dst: str | None, sport: int | None, dport: int | None) -> str:
        return f"{stream_id}|{src}:{sport}>{dst}:{dport}"

    def feed(self, *, stream_id: int | None, frame: int | None, time_s: float | None,
             src: str | None, dst: str | None, sport: int | None, dport: int | None,
             zero: bool, window_full: bool, update: bool, probe: bool, probe_ack: bool,
             window_size: int | None, payload_bytes: int, stream_key: str = "") -> None:
        if stream_id is None or time_s is None:
            return
        key = self._key(stream_id, src, dst, sport, dport)
        stats = self.stats.setdefault(key, {"stream_id": stream_id, "source": src, "destination": dst,
            "source_port": sport, "destination_port": dport, "zero_window_signals": 0, "window_full_events": 0,
            "window_updates": 0, "zero_window_probes": 0, "zero_window_probe_acks": 0, "phase_count": 0,
            "zero_window_duration_seconds": 0.0, "phase_duration_sum": 0.0, "phase_duration_count": 0,
            "maximum_phase_duration": 0.0, "first_time": time_s, "last_time": time_s,
            "payload_bytes": 0, "stream_key": stream_key})
        stats["first_time"] = min(stats["first_time"], time_s)
        stats["last_time"] = max(stats["last_time"], time_s)
        stats["payload_bytes"] += max(0, payload_bytes)
        self._event({"type": "window_full", "frame_number": frame, "relative_seconds": time_s, "stream_id": stream_id}, window_full)
        self._event({"type": "zero_window_probe", "frame_number": frame, "relative_seconds": time_s, "stream_id": stream_id}, probe)
        self._event({"type": "zero_window_probe_ack", "frame_number": frame, "relative_seconds": time_s, "stream_id": stream_id}, probe_ack)
        if window_full: stats["window_full_events"] += 1
        if update: stats["window_updates"] += 1
        if probe: stats["zero_window_probes"] += 1
        if probe_ack: stats["zero_window_probe_acks"] += 1
        if zero:
            stats["zero_window_signals"] += 1
            if key not in self.active:
                phase = {"key": key, "stream_id": stream_id, "source": src, "destination": dst,
                    "source_port": sport, "destination_port": dport, "start_seconds": time_s,
                    "end_seconds": None, "duration_seconds": None, "complete": False,
                    "zero_window_signals": 0, "window_updates": 0, "pre_window_bytes": None,
                    "post_window_bytes": None, "stream_key": stream_key}
                self.active[key] = phase
                stats["phase_count"] += 1
                self._event({"type": "zero_window_phase_started", "frame_number": frame,
                             "relative_seconds": time_s, "stream_id": stream_id}, True)
            self.active[key]["zero_window_signals"] += 1
            self._event({"type": "zero_window_signal", "frame_number": frame,
                         "relative_seconds": time_s, "stream_id": stream_id}, True)
        phase = self.active.get(key)
        if phase and update and window_size is not None and window_size > 0:
            phase["window_updates"] += 1
            phase["end_seconds"] = time_s
            phase["duration_seconds"] = max(0.0, time_s-phase["start_seconds"])
            phase["complete"] = True
            stats["zero_window_duration_seconds"] += phase["duration_seconds"]
            stats["phase_duration_sum"] += phase["duration_seconds"]
            stats["phase_duration_count"] += 1
            stats["maximum_phase_duration"] = max(stats["maximum_phase_duration"], phase["duration_seconds"])
            if len(self.phases) < self.max_events: self.phases.append(phase)
            else: self.omitted_events += 1
            self.active.pop(key, None)
            self._event({"type": "zero_window_phase_ended", "frame_number": frame,
                         "relative_seconds": time_s, "stream_id": stream_id}, True)

    def _event(self, event: dict[str, Any], include: bool) -> None:
        if not include:
            return
        if len(self.events) < self.max_events:
            self.events.append(event)
        else:
            self.omitted_events += 1

    def finalize(self, final_time: float | None) -> tuple[list[dict[str, Any]], list[dict[str, Any]], int]:
        end = final_time or 0.0
        for key, phase in list(self.active.items()):
            stats = self.stats[key]
            phase["end_seconds"] = max(phase["start_seconds"], min(end, stats["last_time"]))
            phase["duration_seconds"] = phase["end_seconds"]-phase["start_seconds"]
            phase["complete"] = False
            phase["incomplete_reason"] = "Keine positive Fensteraktualisierung im beobachteten Bereich gesehen."
            stats["zero_window_duration_seconds"] += phase["duration_seconds"]
            stats["phase_duration_sum"] += phase["duration_seconds"]
            stats["phase_duration_count"] += 1
            stats["maximum_phase_duration"] = max(stats["maximum_phase_duration"], phase["duration_seconds"])
            if len(self.phases) < self.max_events: self.phases.append(phase)
            else: self.omitted_events += 1
            self.active.pop(key, None)
        rows = []
        for value in self.stats.values():
            duration = value.pop("zero_window_duration_seconds")
            duration_sum = value.pop("phase_duration_sum")
            duration_count = value.pop("phase_duration_count")
            max_duration = value.pop("maximum_phase_duration")
            connection_duration = max(0.0, value["last_time"]-value["first_time"])
            value["total_zero_window_duration_seconds"] = round(duration, 6)
            value["average_phase_duration_seconds"] = round(duration_sum/duration_count, 6) if duration_count else 0.0
            value["maximum_phase_duration_seconds"] = round(max_duration, 6)
            value["connection_duration_seconds"] = round(connection_duration, 6)
            value["zero_window_time_share"] = round(duration/connection_duration, 6) if connection_duration > 0 else None
            value["window_signaler"] = value["source"]
            value["window_recipient_direction"] = "peer_to_signaler"
            value["first_observed_seconds"] = value.pop("first_time")
            value["last_observed_seconds"] = value.pop("last_time")
            rows.append(value)
        return rows, self.phases, self.omitted_events


class HTTPAnalyzer:
    STATUS_CODES = {200, 201, 202, 204, 206, 400, 401, 403, 404, 409, 412, 416, 429, 500, 502, 503, 504}

    def __init__(self, max_events: int = 100_000):
        self.max_events = max_events
        self.methods: Counter[str] = Counter()
        self.statuses: Counter[str] = Counter()
        self.per_stream: dict[str, dict[str, Any]] = defaultdict(lambda: {"requests": 0, "responses": 0,
            "content_length_bytes": 0, "http_errors": 0, "response_time_total": 0.0,
            "response_time_count": 0, "response_time_max": 0.0})
        self.pending: dict[str, deque[tuple[float, str]]] = defaultdict(deque)
        self.events: list[dict[str, Any]] = []
        self.azure_events: list[dict[str, Any]] = []
        self.azure_counts: Counter[str] = Counter()
        self.block_sizes: Counter[str] = Counter()
        self.block_hashes: Counter[str] = Counter()
        self.pending_azure: dict[str, deque[dict[str, Any]]] = defaultdict(deque)
        self.omitted_events = 0
        self.omitted_azure_events = 0

    @staticmethod
    def _classify_operation(method: str, uri: str, has_range: bool) -> tuple[str, dict[str, list[str]]]:
        try:
            parsed = urlsplit(uri)
            query = parse_qs(parsed.query, keep_blank_values=True, max_num_fields=100)
        except (ValueError, TypeError):
            query = {}
        comp = (query.get("comp", [""])[0] or "").lower()
        if method == "PUT" and comp == "block": return "PUT_BLOCK", query
        if method == "PUT" and comp == "blocklist": return "PUT_BLOCK_LIST", query
        if method in {"GET", "HEAD"} and comp == "properties": return "GET_BLOB_PROPERTIES", query
        if method == "GET" and query.get("restype") == ["blob"]: return "GET_BLOB_PROPERTIES", query
        if method == "GET" and has_range: return "GET_BLOB_RANGE", query
        if method == "GET" and comp == "range": return "GET_BLOB_RANGE", query
        if method == "HEAD": return "GET_BLOB_PROPERTIES", query
        if method == "GET": return "GET_BLOB", query
        if method == "PUT": return "PUT_BLOB", query
        if method == "DELETE": return "DELETE_BLOB", query
        if method == "OPTIONS": return "OPTIONS_CORS", query
        return "UNKNOWN_BLOB_OPERATION", query

    @staticmethod
    def _safe_method(value: str | None) -> str:
        allowed = {"GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "CONNECT"}
        method = (value or "").upper()
        return method if method in allowed else "OTHER_METHOD"

    def feed(self, *, row: dict[str, str], frame: int | None, time_s: float | None, stream_id: int | None,
             service: str, direction: str, allowed_host: bool) -> None:
        method_raw = row.get("http.request.method")
        status = as_int(row.get("http.response.code"))
        if not method_raw and status is None:
            return
        stream = str(stream_id if stream_id is not None else "unassigned")
        record: dict[str, Any] = {"frame_number": frame, "relative_seconds": time_s,
                                  "stream_id": stream_id, "direction": direction}
        if method_raw:
            method = self._safe_method(method_raw)
            self.methods[method] += 1
            stats = self.per_stream[stream]
            stats["requests"] += 1
            content_length = as_int(row.get("http.content_length"))
            if content_length is not None: stats["content_length_bytes"] += content_length
            uri = row.get("http.request.uri") or ""
            record.update({"kind": "request", "method": method,
                           "range": safe_range(row.get("http.range")),
                           "content_length": content_length,
                           "accept_ranges": "bytes" if (row.get("http.accept_ranges") or "").lower() == "bytes" else None,
                           "content_type": self._safe_content_type(row.get("http.content_type"))})
            if time_s is not None:
                self.pending[stream].append((time_s, method))
                if len(self.pending[stream]) > 2000: self.pending[stream].popleft()
            if allowed_host and service in {"LOCAL_AZURITE_BLOB", "AZURE_BLOB_STORAGE"}:
                operation, query = self._classify_operation(method, uri, bool(row.get("http.range")))
                self.azure_counts[operation] += 1
                if operation == "PUT_BLOCK":
                    if content_length is not None: self.block_sizes[str(content_length)] += 1
                    block_id = query.get("blockid", [""])[0]
                    if block_id:
                        digest = hashlib.sha256(block_id.encode("utf-8", errors="replace")).hexdigest()
                        self.block_hashes[digest] += 1
                safe_op = {"frame_number": frame, "relative_seconds": time_s, "stream_id": stream_id,
                           "operation": operation, "method": method, "content_length": content_length,
                           "direction": direction}
                self.pending_azure[stream].append(safe_op)
                self._append_azure(safe_op)
            self._append(record)
        if status is not None:
            status_key = str(status) if status in self.STATUS_CODES else ("other_4xx" if 400 <= status < 500 else "other_5xx" if status >= 500 else "other_status")
            self.statuses[status_key] += 1
            stats = self.per_stream[stream]
            stats["responses"] += 1
            if status >= 400: stats["http_errors"] += 1
            response_time = None
            if time_s is not None and self.pending[stream]:
                request_time, _ = self.pending[stream].popleft()
                response_time = max(0.0, time_s-request_time)
                stats["response_time_total"] += response_time
                stats["response_time_count"] += 1
                stats["response_time_max"] = max(stats["response_time_max"], response_time)
            record = {"frame_number": frame, "relative_seconds": time_s, "stream_id": stream_id,
                      "kind": "response", "status": status, "direction": direction,
                      "content_length": as_int(row.get("http.content_length")),
                      "content_range": safe_content_range(row.get("http.content_range")),
                      "accept_ranges": "bytes" if (row.get("http.accept_ranges") or "").lower() == "bytes" else None,
                      "range": safe_range(row.get("http.range")), "response_seconds": response_time}
            if allowed_host and service in {"LOCAL_AZURITE_BLOB", "AZURE_BLOB_STORAGE"}:
                matched = self.pending_azure[stream].popleft() if self.pending_azure[stream] else None
                self.azure_counts["successful_http_responses" if 200 <= status < 400 else "failed_http_responses"] += 1
                if matched is not None:
                    matched["status"] = status
                    op = matched.get("operation")
                    success = 200 <= status < 400
                    if op == "PUT_BLOCK": self.azure_counts["successful_block_operations" if success else "failed_block_operations"] += 1
                    if op == "PUT_BLOCK_LIST": self.azure_counts["successful_blocklist_commits" if success else "failed_blocklist_commits"] += 1
                self._append_azure({"frame_number": frame, "relative_seconds": time_s, "stream_id": stream_id,
                                    "operation": "HTTP_RESPONSE", "status": status, "direction": direction})
            self._append(record)

    @staticmethod
    def _safe_content_type(value: str | None) -> str | None:
        if not value: return None
        kind = value.split(";", 1)[0].strip().lower()
        allowed = {"video/mp4", "application/octet-stream", "application/json", "text/plain", "text/html"}
        return kind if kind in allowed else "OTHER_CONTENT_TYPE"

    def _append(self, event: dict[str, Any]) -> None:
        if len(self.events) < self.max_events: self.events.append(event)
        else: self.omitted_events += 1

    def _append_azure(self, event: dict[str, Any]) -> None:
        if len(self.azure_events) < self.max_events: self.azure_events.append(event)
        else: self.omitted_azure_events += 1

    def summaries(self, http_observable: bool) -> tuple[dict[str, Any], dict[str, Any], dict[str, Any]]:
        per_stream = {}
        for stream, stats in self.per_stream.items():
            total = stats.pop("response_time_total")
            count = stats.pop("response_time_count")
            maximum = stats.pop("response_time_max")
            per_stream[stream] = {**stats,
                "average_response_seconds": round(total/count, 6) if count else None,
                "max_response_seconds": round(maximum, 6) if count else None}
        status_summary = dict(sorted(self.statuses.items()))
        http_summary = {"visibility": "observed" if http_observable else "no HTTP metadata visible (may be encrypted TLS)",
            "requests": sum(self.methods.values()), "responses": sum(self.statuses.values()),
            "methods": dict(self.methods), "http_errors": sum(v for k, v in self.statuses.items() if k.startswith("4") or k.startswith("5") or k.startswith("other_4") or k.startswith("other_5")),
            "per_stream": per_stream, "omitted_detail_events": self.omitted_events}
        repeated_blocks = sum(count-1 for count in self.block_hashes.values() if count > 1)
        azure_summary = {"operation_counts": dict(self.azure_counts), "observed_block_sizes_bytes": dict(self.block_sizes),
            "repeated_block_operation_count": repeated_blocks, "range_requests": self.azure_counts.get("GET_BLOB_RANGE", 0),
            "observed_blocklist_commit_requests": self.azure_counts.get("PUT_BLOCK_LIST", 0),
            "omitted_operation_events": self.omitted_azure_events,
            "note": "Ein beobachteter Block-Upload belegt keinen erfolgreichen Commit des gesamten Blobs."}
        return http_summary, status_summary, azure_summary


class ConnectionAttemptAnalyzer:
    def __init__(self):
        self.streams: dict[int, dict[str, Any]] = {}

    def feed(self, stream_id: int | None, src: str | None, dst: str | None, sport: int | None, dport: int | None,
             time_s: float | None, ip_version: int | None, syn: bool, ack: bool, reset: bool, retransmission: bool) -> None:
        if stream_id is None or time_s is None:
            return
        item = self.streams.setdefault(stream_id, {"stream_id": stream_id, "source": src, "destination": dst,
            "source_port": sport, "destination_port": dport, "ip_version": ip_version,
            "syn_packets": 0, "syn_retransmissions": 0, "syn_ack_packets": 0, "resets": 0,
            "first_syn_seconds": None, "first_syn_ack_seconds": None, "handshake_ack_seconds": None,
            "syn_source": None, "syn_destination": None, "last_seconds": time_s})
        item["last_seconds"] = max(item["last_seconds"], time_s)
        if syn and not ack:
            item["syn_packets"] += 1
            if item["syn_source"] is None:
                item["syn_source"], item["syn_destination"] = src, dst
            item["first_syn_seconds"] = time_s if item["first_syn_seconds"] is None else min(item["first_syn_seconds"], time_s)
            if retransmission: item["syn_retransmissions"] += 1
        if syn and ack:
            item["syn_ack_packets"] += 1
            item["first_syn_ack_seconds"] = time_s if item["first_syn_ack_seconds"] is None else min(item["first_syn_ack_seconds"], time_s)
        if ack and not syn and item["first_syn_ack_seconds"] is not None and src == item["syn_source"] and dst == item["syn_destination"]:
            item["handshake_ack_seconds"] = time_s if item["handshake_ack_seconds"] is None else min(item["handshake_ack_seconds"], time_s)
        if reset: item["resets"] += 1

    def results(self) -> tuple[list[dict[str, Any]], dict[str, Any]]:
        attempts = []
        for item in self.streams.values():
            first = item["first_syn_seconds"]
            syn_ack = item["first_syn_ack_seconds"]
            final_ack = item["handshake_ack_seconds"]
            row = {**item,
                "syn_ack_observed": syn_ack is not None,
                "successful_handshake_observed": final_ack is not None,
                "unanswered_syn_candidate": first is not None and syn_ack is None,
                "reset_before_handshake_candidate": item["resets"] > 0 and final_ack is None,
                "syn_ack_delay_seconds": round(syn_ack-first, 6) if syn_ack is not None and first is not None else None,
                "handshake_delay_seconds": round(final_ack-first, 6) if final_ack is not None and first is not None else None}
            row.pop("syn_source", None); row.pop("syn_destination", None); row.pop("handshake_ack_seconds", None)
            attempts.append(row)
        v4 = [x for x in attempts if x["ip_version"] == 4]
        v6 = [x for x in attempts if x["ip_version"] == 6]
        candidates = []
        for left in v4:
            for right in v6:
                if left["source"] == right["source"] and left["destination_port"] == right["destination_port"]:
                    delta = abs((left["first_syn_seconds"] or 0)-(right["first_syn_seconds"] or 0))
                    if delta <= 5:
                        candidates.append({"ipv4_stream_id": left["stream_id"], "ipv6_stream_id": right["stream_id"],
                                           "possible_fallback": True, "time_delta_seconds": round(delta, 6),
                                           "confirmed": False})
        summary = {"ipv4_attempts": len(v4), "ipv6_attempts": len(v6),
            "successful_handshakes": sum(x["successful_handshake_observed"] for x in attempts),
            "syn_retransmissions": sum(x["syn_retransmissions"] for x in attempts),
            "unanswered_syn_candidates": sum(x["unanswered_syn_candidate"] for x in attempts),
            "tcp_resets": sum(x["resets"] for x in attempts),
            "possible_ipv6_fallbacks": candidates,
            "fallback_note": "Nur ein zeitnahes IPv4/IPv6-Muster gleicher anonymisierter Quelle und Zielport ist Kandidat, kein gesicherter Fallback."}
        return attempts, summary
