from __future__ import annotations

import json
import platform
import time
from collections import Counter
from dataclasses import asdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from .anonymizer import Anonymizer, classify_service
from .deep_analysis import ConnectionAttemptAnalyzer, HTTPAnalyzer, ServiceClassifier, TCPWindowAnalyzer
from .exporter import create_zip, enforce_budget, measure_export, write_csv, write_json, write_jsonl
from .profiles import ANALYSIS_FIELDS, CORE_FIELDS, INTERNAL_ONLY_FIELDS, Profile
from .report import build_prompt, build_report, build_start_here
from .sanitizer import verify_export_tree
from .statistics import AggregateStore, Flow, as_float, as_int, dns_rcode, safe_content_range, safe_http_content_type, safe_range, tcp_flag_names, truthy
from .tshark import TsharkError, inventory, make_filter, open_rows, validate_filter


def _event(frame: int | None, seconds: float | None, fields: dict[str, Any]) -> dict[str, Any]:
    result: dict[str, Any] = {}
    if frame is not None: result["frame_number"] = frame
    if seconds is not None: result["relative_seconds"] = round(seconds, 6)
    result.update({k: v for k, v in fields.items() if v is not None and v != ""})
    return result


def _safe_enum(value: str | None, allowed: set[str]) -> str | None:
    if not value:
        return None
    return value if value.lower() in allowed else "OTHER"


def analyze(source: Path, output: Path, profile: Profile, project_root: Path, *, user_filter: str | None = None,
            max_packets: int = 2000, max_tokens: int | None = 20000, max_size_mb: int = 5,
            start_seconds: float | None = None, end_seconds: float | None = None, tcp_stream: int | None = None,
            anonymize: bool = True, include_hostnames: bool = False, create_zip_file: bool = False,
            progress_interval: int = 10000, max_streams: int = 5000, bucket_seconds: float = 1) -> Path:
    source = source.expanduser().resolve(strict=True)
    if not source.is_file() or source.suffix.lower() not in {".pcap", ".pcapng", ".cap"}:
        raise ValueError("Eingabe muss eine vorhandene PCAP-, PCAPNG- oder CAP-Datei sein.")
    if source.stat().st_size == 0: raise ValueError("Die Mitschnittdatei ist leer.")
    if start_seconds is not None and start_seconds < 0: raise ValueError("StartSeconds darf nicht negativ sein.")
    if end_seconds is not None and end_seconds < 0: raise ValueError("EndSeconds darf nicht negativ sein.")
    if start_seconds is not None and end_seconds is not None and end_seconds < start_seconds: raise ValueError("EndSeconds muss nach StartSeconds liegen.")
    if tcp_stream is not None and tcp_stream < 0: raise ValueError("TcpStream darf nicht negativ sein.")
    if not 1 <= max_packets <= 100000: raise ValueError("MaxPackets muss zwischen 1 und 100000 liegen.")
    if (max_tokens is not None and not 1 <= max_tokens <= 10000000) or not 1 <= max_size_mb <= 1000: raise ValueError("Exportbudget außerhalb des erlaubten Bereichs.")
    if not 0.1 <= bucket_seconds <= 3600: raise ValueError("BucketSeconds muss zwischen 0,1 und 3600 liegen.")
    exe = __import__("pcap_to_llm.tshark", fromlist=["find_tshark"]).find_tshark(project_root)
    if not exe: raise TsharkError("TShark fehlt. Installiere Wireshark oder setze TSHARK_PATH.")
    inv = inventory(exe)
    wants_http_internal = bool(set(profile.areas).intersection({"http", "azure"}))
    requested_fields = (*CORE_FIELDS, *ANALYSIS_FIELDS, *profile.fields, *(INTERNAL_ONLY_FIELDS if wants_http_internal else ()))
    fields = tuple(field for field in dict.fromkeys(requested_fields) if field in inv.fields)
    missing = sorted(set((*CORE_FIELDS, *profile.fields)) - inv.fields)
    display_filter = make_filter(profile, user_filter, start_seconds, end_seconds, tcp_stream)
    validate_filter(exe, source, display_filter)
    output = output.expanduser().resolve()
    if output == source.parent or source in output.parents or output in source.parents:
        raise ValueError("Eingabe- und Ausgabeordner dürfen sich nicht überschneiden.")
    output.mkdir(parents=True, exist_ok=True)
    if any(output.iterdir()):
        raise ValueError("Ausgabeordner muss leer sein, damit ZIP und Sicherheitsprüfung nur diesen Export enthalten.")
    events: dict[str, list[dict[str, Any]]] = {name: [] for name in ("dns", "tls", "http", "errors")}
    omitted_events: Counter[str] = Counter()
    protocols: Counter[str] = Counter()
    error_counts: Counter[str] = Counter()
    service_classifier = ServiceClassifier(project_root / "config" / "services.json")
    http_analyzer = HTTPAnalyzer(profile.event_limit)
    window_analyzer = TCPWindowAnalyzer(profile.event_limit)
    attempt_analyzer = ConnectionAttemptAnalyzer()
    anonymizer = Anonymizer(anonymize, include_hostnames)
    db = AggregateStore(bucket_seconds)
    packet_details: list[dict[str, Any]] = []
    packets = frame_bytes_total = tcp_payload_total = 0
    http_range_count = http_206_count = http_416_count = 0
    first_time: float | None = None; last_time: float | None = None
    tcp_gaps = 0; last_tcp_time: float | None = None
    row_stream = open_rows(exe, source, display_filter, fields)
    complete = False
    connection_rows: list[dict[str, Any]] = []
    throughput_rows: list[dict[str, Any]] = []
    throughput_stream_rows: list[dict[str, Any]] = []
    throughput_service_rows: list[dict[str, Any]] = []
    tcp_window_rows: list[dict[str, Any]] = []
    tcp_window_phases: list[dict[str, Any]] = []
    tcp_window_omitted = 0
    attempt_rows: list[dict[str, Any]] = []
    attempts_summary: dict[str, Any] = {}
    http_summary: dict[str, Any] = {}
    http_status_summary: dict[str, Any] = {}
    azure_operations_summary: dict[str, Any] = {}
    http_observed = False
    encrypted_tls_seen = False
    retransmitted_payload_total = 0
    window_observed = False
    service_summary: dict[str, dict[str, Any]] = {}
    start_clock = time.monotonic()
    try:
        for row in row_stream:
            packets += 1
            t = as_float(row.get("frame.time_relative")); frame = as_int(row.get("frame.number"))
            size = as_int(row.get("frame.len")) or 0
            frame_bytes_total += size
            if t is not None:
                first_time = t if first_time is None else min(first_time, t); last_time = t if last_time is None else max(last_time, t)
            proto_parts = (row.get("frame.protocols") or "").split(":")
            encrypted_tls_seen = encrypted_tls_seen or "tls" in proto_parts
            for proto in proto_parts: protocols[proto[:40]] += 1
            src_raw = row.get("ip.src") or row.get("ipv6.src"); dst_raw = row.get("ip.dst") or row.get("ipv6.dst")
            dns_name_raw = row.get("dns.qry.name")
            if dns_name_raw:
                service_classifier.observe_dns(dns_name_raw, [address for field in ("dns.a", "dns.aaaa")
                    for address in (row.get(field) or "").split(",") if address.strip()])
            src = anonymizer.ip(src_raw); dst = anonymizer.ip(dst_raw)
            sport = as_int(row.get("tcp.srcport") or row.get("udp.srcport")); dport = as_int(row.get("tcp.dstport") or row.get("udp.dstport"))
            stream = as_int(row.get("tcp.stream")); udp_stream = as_int(row.get("udp.stream"))
            tcp_len = as_int(row.get("tcp.len")) or 0; tcp_payload_total += tcp_len
            proto = "TCP" if row.get("tcp.stream") or row.get("tcp.srcport") else ("UDP" if row.get("udp.srcport") else "OTHER")
            service, service_evidence, direction = service_classifier.classify(stream, row.get("tls.handshake.extensions_server_name") or row.get("http.host") or dns_name_raw,
                src_raw, dst_raw, sport, dport, proto)
            if proto != "OTHER" and t is not None:
                key = f"{proto}|{src_raw}|{sport}|{dst_raw}|{dport}|{stream if stream is not None else udp_stream}"
                flag_rst = int(truthy(row.get("tcp.flags.reset")))
                retransmitted_bytes = tcp_len if truthy(row.get("tcp.analysis.retransmission")) or truthy(row.get("tcp.analysis.fast_retransmission")) else 0
                retransmitted_payload_total += retransmitted_bytes
                db.add(Flow(key, proto, src, dst, sport, dport, stream if stream is not None else udp_stream,
                            service, 1, size, tcp_len, int(truthy(row.get("tcp.analysis.retransmission"))) + int(truthy(row.get("tcp.analysis.fast_retransmission"))),
                            int(truthy(row.get("tcp.analysis.duplicate_ack"))), int(truthy(row.get("tcp.analysis.out_of_order"))),
                            int(truthy(row.get("tcp.analysis.lost_segment"))), flag_rst, t, t,
                            as_float(row.get("tcp.analysis.ack_rtt")) or 0.0, int(as_float(row.get("tcp.analysis.ack_rtt")) is not None),
                            retransmitted_bytes), t, size, f"{stream}:{direction}", service, direction, tcp_len)
            if proto == "TCP" and t is not None:
                is_zero = truthy(row.get("tcp.analysis.zero_window"))
                window_observed = window_observed or any(row.get(x) for x in ("tcp.analysis.zero_window", "tcp.analysis.window_full", "tcp.analysis.window_update", "tcp.analysis.zero_window_probe", "tcp.analysis.zero_window_probe_ack"))
                window_analyzer.feed(stream_id=stream, frame=frame, time_s=t, src=src, dst=dst, sport=sport, dport=dport,
                    zero=is_zero, window_full=truthy(row.get("tcp.analysis.window_full")),
                    update=truthy(row.get("tcp.analysis.window_update")), probe=truthy(row.get("tcp.analysis.zero_window_probe")),
                    probe_ack=truthy(row.get("tcp.analysis.zero_window_probe_ack")), window_size=as_int(row.get("tcp.window_size_value")),
                    payload_bytes=tcp_len, stream_key=f"{stream}:{direction}")
                flags = as_int(row.get("tcp.flags")) or 0
                attempt_analyzer.feed(stream, src, dst, sport, dport, t, 6 if (row.get("ipv6.src") or row.get("ipv6.dst")) else 4,
                    bool(flags & 0x002), bool(flags & 0x010), bool(flags & 0x004),
                    truthy(row.get("tcp.analysis.retransmission")) or truthy(row.get("tcp.analysis.fast_retransmission")))
            if stream is not None and (row.get("http.request.method") or row.get("http.response.code")):
                http_observed = True
                http_analyzer.feed(row=row, frame=frame, time_s=t, stream_id=stream, service=service,
                    direction=direction, allowed_host=service in {"LOCAL_AZURITE_BLOB", "AZURE_BLOB_STORAGE"})
            if proto == "TCP" and t is not None:
                if last_tcp_time is not None and t-last_tcp_time > 30: tcp_gaps += 1
                last_tcp_time = t
            if packets <= min(max_packets, profile.packet_limit):
                detail = _event(frame, t, {"protocols": row.get("frame.protocols"), "source": src, "destination": dst,
                    "source_port": sport, "destination_port": dport, "tcp_stream": stream, "udp_stream": udp_stream,
                    "frame_bytes": size, "tcp_payload_bytes": tcp_len, "tcp_flags": tcp_flag_names(row.get("tcp.flags")),
                    "tcp_syn": truthy(row.get("tcp.flags.syn")), "tcp_fin": truthy(row.get("tcp.flags.fin")),
                    "tcp_reset": truthy(row.get("tcp.flags.reset")),
                    "tcp_retransmission": truthy(row.get("tcp.analysis.retransmission")) or truthy(row.get("tcp.analysis.fast_retransmission")),
                    "tcp_duplicate_ack": truthy(row.get("tcp.analysis.duplicate_ack")), "tcp_out_of_order": truthy(row.get("tcp.analysis.out_of_order")),
                    "tcp_lost_segment": truthy(row.get("tcp.analysis.lost_segment")), "tcp_zero_window": truthy(row.get("tcp.analysis.zero_window")),
                    "tcp_window_full": truthy(row.get("tcp.analysis.window_full")), "ack_rtt_seconds": as_float(row.get("tcp.analysis.ack_rtt"))})
                packet_details.append(detail)
            if row.get("dns.qry.name") or row.get("dns.flags.rcode"):
                name = anonymizer.hostname(row.get("dns.qry.name"))
                if len(events["dns"]) < profile.event_limit: events["dns"].append(_event(frame, t, {"query": name, "query_type": as_int(row.get("dns.qry.type")), "response_code": dns_rcode(row.get("dns.flags.rcode")), "resolution_seconds": as_float(row.get("dns.time"))}))
                else: omitted_events["dns"] += 1
            if row.get("tls.handshake.type") or row.get("tls.alert_message.desc") or row.get("tls.handshake.extensions_server_name"):
                if len(events["tls"]) < profile.event_limit: events["tls"].append(_event(frame, t, {"version": _safe_enum(row.get("tls.handshake.version"), {"0x0301", "0x0302", "0x0303", "0x0304", "0x0300"}), "handshake_type": as_int(row.get("tls.handshake.type")),
                    "alert_description": as_int(row.get("tls.alert_message.desc")), "server_name": anonymizer.hostname(row.get("tls.handshake.extensions_server_name")),
                    "alpn": _safe_enum(row.get("tls.handshake.extensions_alpn_str"), {"h2", "http/1.1", "h3", "h3-29", "acme-tls/1"})}))
                else: omitted_events["tls"] += 1
            if any(row.get(x) for x in ("http.request.method", "http.response.code", "http.range", "http.content_range")):
                http_status_value = as_int(row.get("http.response.code"))
                if row.get("http.range"): http_range_count += 1
                if http_status_value == 206: http_206_count += 1
                if http_status_value == 416: http_416_count += 1
            response_code = dns_rcode(row.get("dns.flags.rcode"))
            error = {"retransmission": truthy(row.get("tcp.analysis.retransmission")), "fast_retransmission": truthy(row.get("tcp.analysis.fast_retransmission")),
                     "duplicate_ack": truthy(row.get("tcp.analysis.duplicate_ack")), "out_of_order": truthy(row.get("tcp.analysis.out_of_order")),
                     "lost_segment": truthy(row.get("tcp.analysis.lost_segment")), "zero_window": truthy(row.get("tcp.analysis.zero_window")),
                     "window_full": truthy(row.get("tcp.analysis.window_full")), "reset": truthy(row.get("tcp.flags.reset")),
                     "dns_response_code": response_code if response_code not in {None, "NOERROR"} else None}
            for name in ("retransmission", "fast_retransmission", "duplicate_ack", "out_of_order", "lost_segment", "zero_window", "window_full", "reset"):
                if error[name]: error_counts[name] += 1
            if response_code in {"NXDOMAIN", "SERVFAIL"}:
                error_counts[response_code.lower()] += 1
            tls_alert = as_int(row.get("tls.alert_message.desc"))
            http_status = as_int(row.get("http.response.code"))
            if tls_alert is not None: error_counts["tls_alert"] += 1
            if http_status is not None and http_status >= 400: error_counts[f"http_status_{http_status}"] += 1
            if tls_alert is not None: error["tls_alert"] = tls_alert
            if http_status is not None and http_status >= 400: error["http_error_status"] = http_status
            if any(error.values()):
                if len(events["errors"]) < profile.event_limit: events["errors"].append(_event(frame, t, {k: v for k, v in error.items() if v}))
                else: omitted_events["errors"] += 1
            if progress_interval > 0 and packets % progress_interval == 0:
                print(f"Verarbeitet: {packets:,} Pakete | {packets/max(0.001,time.monotonic()-start_clock):,.0f} Pakete/s", flush=True)
        code, diagnostic = row_stream.finish()
        if code != 0: raise TsharkError("TShark konnte den Mitschnitt nicht vollständig analysieren." + (f" {diagnostic}" if diagnostic else ""))
        summary_connection_count = db.flow_count()
        service_summary = db.service_summary()
        tcp_stream_count = db.tcp_stream_count()
        for flow in db.flows(max_streams):
            item = asdict(flow)
            item.pop("key", None)
            item["protocol"] = item.pop("proto")
            item["source"] = item.pop("src")
            item["destination"] = item.pop("dst")
            item["source_port"] = item.pop("src_port")
            item["destination_port"] = item.pop("dst_port")
            item["observed_frame_bytes"] = item.pop("frame_bytes")
            item["service_category"] = item.pop("service")
            item["service_evidence"] = service_classifier.stream_services.get(flow.stream_id, (item["service_category"], "flow metadata"))[1]
            item["direction_hint"] = service_classifier.direction_hint(item["source_port"], item["destination_port"])
            item.pop("tcp_payload_bytes", None)
            item["average_ack_rtt_seconds"] = round(flow.ack_rtt_total / flow.ack_rtt_samples, 6) if flow.ack_rtt_samples else None
            item["duration_seconds"] = round(flow.last_seconds-flow.first_seconds, 6)
            item["estimated_observed_mib_per_second"] = round(flow.frame_bytes/(flow.last_seconds-flow.first_seconds)/(1024*1024), 6) if flow.last_seconds > flow.first_seconds else None
            item["estimated_unique_tcp_payload_bytes"] = max(0, flow.tcp_payload_bytes-flow.retransmitted_payload_bytes)
            item.pop("ack_rtt_total")
            item.pop("ack_rtt_samples")
            item.pop("retransmitted_payload_bytes")
            connection_rows.append(item)
        throughput_rows, _ = db.throughput()
        throughput_stream_rows = db.throughput_by_stream()
        throughput_service_rows = db.throughput_by_service()
        tcp_window_rows, tcp_window_phases, tcp_window_omitted = window_analyzer.finalize(last_time)
        for phase in tcp_window_phases:
            stream_key = phase.pop("stream_key", "")
            phase.pop("key", None)
            phase["pre_window_bytes_5s"] = db.payload_between(stream_key, phase["start_seconds"]-5, phase["start_seconds"])
            phase["post_window_bytes_5s"] = db.payload_between(stream_key, phase["end_seconds"], phase["end_seconds"]+5)
            phase["pre_window_mib_per_second"] = round(phase["pre_window_bytes_5s"]/5/(1024*1024), 6)
            phase["post_window_mib_per_second"] = round(phase["post_window_bytes_5s"]/5/(1024*1024), 6)
        for window_row in tcp_window_rows:
            stream_key = window_row.pop("stream_key", "")
            window_row["pre_window_bytes_5s"] = db.payload_between(stream_key, window_row["first_observed_seconds"]-5, window_row["first_observed_seconds"])
            window_row["post_window_bytes_5s"] = db.payload_between(stream_key, window_row["last_observed_seconds"], window_row["last_observed_seconds"]+5)
        attempt_rows, attempts_summary = attempt_analyzer.results()
        http_summary, http_status_summary, azure_operations_summary = http_analyzer.summaries(http_observed)
        complete = True
    except KeyboardInterrupt:
        row_stream.finish(interrupted=True)
        raise
    except BaseException:
        row_stream.finish(interrupted=True)
        raise
    finally:
        db.close()
    summary = {"packets_observed": packets, "capture_size_bytes": source.stat().st_size, "observed_frame_bytes": frame_bytes_total,
               "tcp_payload_bytes": tcp_payload_total, "observed_duration_seconds": round((last_time-first_time), 6) if first_time is not None and last_time is not None else None,
               "first_relative_seconds": first_time, "last_relative_seconds": last_time, "connection_count": summary_connection_count,
               "error_counts": dict(error_counts)}
    streaming = {"observed_frame_bytes": frame_bytes_total, "tcp_payload_bytes": tcp_payload_total,
                 "estimated_unique_tcp_payload_bytes": max(0, tcp_payload_total-retransmitted_payload_total),
                 "retransmitted_tcp_payload_bytes": retransmitted_payload_total, "http_range_requests": http_range_count,
                 "http_206_responses": http_206_count,
                 "http_416_responses": http_416_count,
                 "possible_tcp_gaps_over_30s": tcp_gaps, "transport_flow_groups": summary_connection_count,
                 "download_progress_percent": None, "time_to_first_response_seconds": None,
                 "average_observed_mib_per_second": round(frame_bytes_total/(last_time-first_time)/(1024*1024), 6) if first_time is not None and last_time is not None and last_time > first_time else None,
                 "peak_observed_mib_per_second": max((point["observed_mib_per_second"] for point in throughput_rows), default=0.0)}
    direction_totals = {"upload": {"payload_bytes": 0, "flows": 0}, "download": {"payload_bytes": 0, "flows": 0}}
    for flow in connection_rows:
        direction_key = "upload" if flow.get("direction_hint") == "client_to_service" else "download" if flow.get("direction_hint") == "service_to_client" else None
        if direction_key:
            direction_totals[direction_key]["payload_bytes"] += flow.get("estimated_unique_tcp_payload_bytes", 0)
            direction_totals[direction_key]["flows"] += 1
    intervals = []
    for flow in connection_rows:
        if flow.get("protocol") == "TCP" and flow.get("stream_id") is not None:
            intervals.append((flow["first_seconds"], flow["last_seconds"], flow["stream_id"]))
    by_stream: dict[int, tuple[float, float]] = {}
    for start, end, stream_id in intervals:
        old = by_stream.get(stream_id)
        by_stream[stream_id] = (min(start, old[0]), max(end, old[1])) if old else (start, end)
    sweep = [(start, 1) for start, _ in by_stream.values()] + [(end, -1) for _, end in by_stream.values()]
    active = max_active = 0
    for _, delta in sorted(sweep, key=lambda x: (x[0], x[1])):
        active += delta; max_active = max(max_active, active)
    observed_times = [point["relative_seconds"] for point in throughput_rows]
    gap_threshold = 2 * bucket_seconds
    pauses = [max(0.0, right-left-bucket_seconds) for left, right in zip(observed_times, observed_times[1:]) if right-left > gap_threshold]
    streaming["upload"] = {**direction_totals["upload"], "estimated_unique_payload_bytes": direction_totals["upload"]["payload_bytes"]}
    streaming["download"] = {**direction_totals["download"], "estimated_unique_payload_bytes": direction_totals["download"]["payload_bytes"]}
    whole_duration = summary["observed_duration_seconds"] or 0
    for direction_name in ("upload", "download"):
        value = direction_totals[direction_name]["payload_bytes"]
        streaming[direction_name]["average_unique_mib_per_second_over_capture"] = round(value / whole_duration / (1024*1024), 6) if whole_duration > 0 else None
    streaming["maximum_concurrent_tcp_streams_observed"] = max_active
    streaming["capture_traffic_pauses"] = {"count": len(pauses), "estimated_seconds": round(sum(pauses), 6),
        "definition": f"Global capture time-series gap > {gap_threshold:g} s; not an application playback stall."}
    http_summary["visibility"] = "observed" if http_observed else ("unknown_due_to_tls_encryption" if encrypted_tls_seen else "no_http_metadata_observed")
    summary["tcp_window_phase_count"] = sum(int(x.get("phase_count") or 0) for x in tcp_window_rows)
    summary["tcp_zero_window_total_seconds"] = round(sum(float(x.get("total_zero_window_duration_seconds") or 0) for x in tcp_window_rows), 6)
    summary["tcp_window_signal_count"] = sum(int(x.get("zero_window_signals") or 0) for x in tcp_window_rows)
    summary["http_status_counts"] = http_status_summary
    summary["http_requests"] = http_summary.get("requests", 0)
    summary["http_error_count"] = http_summary.get("http_errors", 0)
    summary["tcp_stream_count"] = tcp_stream_count
    throughput_summary = {"duration_seconds": summary["observed_duration_seconds"],
        "observed_frame_bytes": frame_bytes_total, "tcp_payload_bytes": tcp_payload_total,
        "estimated_unique_tcp_payload_bytes": max(0, tcp_payload_total-retransmitted_payload_total),
        "retransmitted_tcp_payload_bytes": retransmitted_payload_total,
        "average_frame_mib_per_second": streaming["average_observed_mib_per_second"],
        "peak_frame_mib_per_second": streaming["peak_observed_mib_per_second"],
        "upload_unique_tcp_payload_bytes_estimate": direction_totals["upload"]["payload_bytes"],
        "download_unique_tcp_payload_bytes_estimate": direction_totals["download"]["payload_bytes"],
        "upload_average_mib_per_second_over_capture": streaming["upload"]["average_unique_mib_per_second_over_capture"],
        "download_average_mib_per_second_over_capture": streaming["download"]["average_unique_mib_per_second_over_capture"],
        "maximum_concurrent_tcp_streams_observed": max_active,
        "capture_traffic_pause_count": len(pauses), "capture_traffic_pause_seconds_estimate": round(sum(pauses), 6),
        "time_bucket_seconds": bucket_seconds,
        "limitations": ["Frames can include retransmissions.", "Unique TCP payload is an estimate based on Wireshark retransmission flags.", "Capture loss and network offloading may affect results."]}
    azure_summary = {"service_categories": service_summary,
                     "note": "Dienstkategorien stammen aus beobachteten TLS-SNI/DNS-Namen und Ports; verschlüsselter HTTP-Status und Blob-Operationen bleiben unbekannt."}
    output.mkdir(parents=True, exist_ok=True)
    filter_description = "Benutzerdefinierter Filter angewendet (Inhalt redaktiert)" if user_filter is not None else ("Profil-/Zeitbereichsfilter angewendet (Inhalt redaktiert)" if display_filter else "Kein zusätzlicher Filter")
    areas = set(profile.areas)
    names = ["summary.json", "connections.json", "protocols.json", "http_summary.json", "http_status_codes.json",
             "throughput_summary.json", "throughput.csv", "tcp_windows.json"]
    write_json(output/"summary.json", {**summary, "protocol_frame_counts": dict(protocols), "filter_description": filter_description, "analysis_complete": complete})
    write_json(output/"protocols.json", {"frame_protocol_counts": dict(protocols)})
    write_json(output/"connections.json", connection_rows)
    # P0 aggregates are emitted for every profile; detail areas only control event-level exports.
    write_json(output/"http_summary.json", http_summary); names.extend(["http_summary.json"])
    write_json(output/"http_status_codes.json", http_status_summary); names.append("http_status_codes.json")
    write_json(output/"throughput_summary.json", throughput_summary); names.append("throughput_summary.json")
    write_csv(output/"throughput.csv", throughput_rows); names.append("throughput.csv")
    write_json(output/"tcp_windows.json", {"aggregate": {
            "stream_direction_count": len(tcp_window_rows),
            "zero_window_signal_count": sum(int(x.get("zero_window_signals") or 0) for x in tcp_window_rows),
            "window_full_event_count": sum(int(x.get("window_full_events") or 0) for x in tcp_window_rows),
            "window_update_count": sum(int(x.get("window_updates") or 0) for x in tcp_window_rows),
            "zero_window_probe_count": sum(int(x.get("zero_window_probes") or 0) for x in tcp_window_rows),
            "zero_window_probe_ack_count": sum(int(x.get("zero_window_probe_acks") or 0) for x in tcp_window_rows),
            "phase_count": sum(int(x.get("phase_count") or 0) for x in tcp_window_rows),
            "total_phase_duration_seconds": round(sum(float(x.get("total_zero_window_duration_seconds") or 0) for x in tcp_window_rows), 6),
            "incomplete_phase_count": sum(1 for x in tcp_window_phases if not x.get("complete")),
        }, "streams": tcp_window_rows, "phases": tcp_window_phases,
        "omitted_detail_events": tcp_window_omitted,
        "interpretation": "Observed receiver-advertised window signals; cause is not inferred."}); names.append("tcp_windows.json")
    if "azure" in areas or "service-analysis" in areas:
        write_json(output/"azure.json", azure_summary); names.append("azure.json")
        write_json(output/"services.json", {"classification": "bidirectional TCP/UDP stream", "categories": service_summary,
            "stream_count": tcp_stream_count, "confidence_note": "DNS/TLS/HTTP host evidence is stronger than configured-port heuristics."}); names.append("services.json")
        write_json(output/"service_flows.json", connection_rows); names.append("service_flows.json")
    if "streaming" in areas:
        write_json(output/"streaming.json", streaming); names.append("streaming.json")
        write_csv(output/"throughput_by_stream.csv", throughput_stream_rows); names.append("throughput_by_stream.csv")
        write_csv(output/"throughput_by_service.csv", throughput_service_rows); names.append("throughput_by_service.csv")
    if "tcp-windows" in areas or profile.name in {"full", "performance", "azure-upload", "azure-download", "azure-streaming", "docker-performance"}:
        write_csv(output/"tcp_windows.csv", tcp_window_phases); names.append("tcp_windows.csv")
        write_jsonl(output/"tcp_window_events.jsonl", window_analyzer.events); names.append("tcp_window_events.jsonl")
    if "connection-failures" in areas or profile.name in {"full", "connection-failures"}:
        write_json(output/"connection_attempts.json", attempt_rows); names.append("connection_attempts.json")
        write_json(output/"ipv4_ipv6_summary.json", attempts_summary); names.append("ipv4_ipv6_summary.json")
    if "http" in areas or profile.name in {"full", "azure-upload", "azure-download", "azure-streaming"}:
        write_jsonl(output/"http_requests.jsonl", http_analyzer.events); names.append("http_requests.jsonl")
    if "azure" in areas or profile.name in {"full", "azure-upload", "azure-download", "azure-streaming"}:
        write_json(output/"azure_operations.json", http_analyzer.azure_events); names.append("azure_operations.json")
        write_json(output/"azure_operations_summary.json", azure_operations_summary); names.append("azure_operations_summary.json")
    for name in ("dns", "tls", "http"):
        if name not in areas:
            continue
        write_jsonl(output/f"{name}.jsonl", events[name])
        names.append(f"{name}.jsonl")
    write_jsonl(output/"errors.jsonl", events["errors"]); names.append("errors.jsonl")
    if "connections" in areas:
        write_jsonl(output/"packets.jsonl", packet_details); names.append("packets.jsonl")
    manifest = {"created_utc": datetime.now(timezone.utc).isoformat(), "source_type": source.suffix.lower(), "profile": profile.name,
        "pcap_to_llm_version": "0.1.0", "python_version": platform.python_version(),
        "profile_description": profile.description, "tshark_version": inv.version, "analysis_complete": complete,
        "filter_description": filter_description, "unsupported_fields": missing, "limits": {"max_packets": max_packets, "max_streams": max_streams,
        "max_tokens": max_tokens, "max_size_bytes": max_size_mb*1024*1024}, "anonymization": {"enabled": anonymize, "include_hostnames": include_hostnames},
        "export_metrics": {"measured_bytes": 0, "estimated_tokens": 0, "budget_trimmed": False},
        "http_visibility": http_summary.get("visibility"),
        "http_aggregates_preserved": True,
        "tcp_window_phases": summary["tcp_window_phase_count"],
        "tcp_window_events_omitted": tcp_window_omitted,
        "omitted_events": dict(omitted_events),
        "omitted_packets": max(0, packets-len(packet_details)),
        "omitted_connections": max(0, summary_connection_count-len(connection_rows)),
        "notes": ["Paketlimit begrenzt nur packets.jsonl; Aggregationen werden über alle Pakete berechnet.", "HTTP-Metadaten fehlen bei nicht entschlüsseltem TLS."]}
    write_text = (output/"REPORT.md")
    write_text.write_text(build_report(summary, connection_rows, dict(protocols), dict(error_counts), streaming, manifest), encoding="utf-8")
    names.extend(["REPORT.md", "LLM_PROMPT.md", "START_HERE.md", "manifest.json"])
    (output/"LLM_PROMPT.md").write_text(build_prompt(profile.name, names, not complete), encoding="utf-8")
    (output/"START_HERE.md").write_text(build_start_here(names, profile.name), encoding="utf-8")
    write_json(output/"manifest.json", manifest)
    for _ in range(5):
        metrics = enforce_budget(output, max_size_mb*1024*1024, max_tokens, profile.priorities)
        manifest["export_metrics"].update(metrics)
        write_json(output/"manifest.json", manifest)
        write_text.write_text(build_report(summary, connection_rows, dict(protocols), dict(error_counts), streaming, manifest, service_summary), encoding="utf-8")
        measured_bytes, measured_tokens = measure_export(output)
        if measured_bytes <= max_size_mb*1024*1024 and (max_tokens is None or measured_tokens <= max_tokens):
            manifest["export_metrics"]["measured_bytes"] = measured_bytes
            manifest["export_metrics"]["estimated_tokens"] = measured_tokens
            write_json(output/"manifest.json", manifest)
            break
    else:
        raise ValueError("Exportgröße konnte nach der Manifest-Erstellung nicht innerhalb des Budgets gehalten werden.")
    verify_export_tree(output)
    if create_zip_file:
        create_zip(output)
        verify_export_tree(output)
    print(f"Abgeschlossen: {packets:,} Pakete verarbeitet. Ausgabe: {output}")
    return output
