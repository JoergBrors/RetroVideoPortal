from __future__ import annotations

import csv
import json
from pathlib import Path
from typing import Any


def load_metrics(path: Path) -> dict[str, Any]:
    summary_path = path / "summary.json"
    summary = json.loads(summary_path.read_text(encoding="utf-8")) if summary_path.is_file() else {}
    stream_path = path / "streaming.json"
    stream = json.loads(stream_path.read_text(encoding="utf-8")) if stream_path.is_file() else {}
    windows_path = path / "tcp_windows.json"
    windows = json.loads(windows_path.read_text(encoding="utf-8")) if windows_path.is_file() else {}
    http_path = path / "http_summary.json"
    http = json.loads(http_path.read_text(encoding="utf-8")) if http_path.is_file() else {}
    attempts_path = path / "connection_attempts.json"
    attempts = json.loads(attempts_path.read_text(encoding="utf-8")) if attempts_path.is_file() else []
    attempt_summary_path = path / "ipv4_ipv6_summary.json"
    attempt_summary = json.loads(attempt_summary_path.read_text(encoding="utf-8")) if attempt_summary_path.is_file() else {}
    phases = windows.get("phases", []) if isinstance(windows, dict) else []
    window_streams = windows.get("streams", []) if isinstance(windows, dict) else []
    durations = [float(p["duration_seconds"]) for p in phases if p.get("duration_seconds") is not None]
    total_window_duration = sum(float(s.get("total_zero_window_duration_seconds") or 0) for s in window_streams) if window_streams else sum(durations)
    phase_count = sum(int(s.get("phase_count") or 0) for s in window_streams) if window_streams else len(phases)
    signal_count = sum(int(s.get("zero_window_signals") or 0) for s in window_streams) if window_streams else summary.get("tcp_window_signal_count")
    errors = summary.get("error_counts", {})
    connections_path = path / "connections.json"
    connections = json.loads(connections_path.read_text(encoding="utf-8")) if connections_path.is_file() else []
    def direction_stats(label: str) -> tuple[float | None, int]:
        selected = [c for c in connections if c.get("direction_hint") == label and c.get("protocol") == "TCP"]
        if not selected:
            return None, 0
        first = min((c.get("first_seconds", 0) for c in selected), default=0)
        last = max((c.get("last_seconds", 0) for c in selected), default=first)
        volume = sum(c.get("estimated_unique_tcp_payload_bytes", 0) for c in selected)
        seconds = max(0, last-first)
        return (round(seconds, 6), round(volume / seconds / (1024*1024), 6) if seconds else 0)
    upload_duration, upload_rate = direction_stats("client_to_service")
    download_duration, download_rate = direction_stats("service_to_client")
    return {
        "case": path.name,
        "capture_size_bytes": summary.get("capture_size_bytes"),
        "packets_observed": summary.get("packets_observed"),
        "tcp_stream_count": summary.get("tcp_stream_count", summary.get("connection_count")),
        "duration_seconds": summary.get("observed_duration_seconds"),
        "upload_duration_seconds": upload_duration,
        "download_duration_seconds": download_duration,
        "upload_average_mib_per_second": upload_rate,
        "download_average_mib_per_second": download_rate,
        "observed_frame_bytes": summary.get("observed_frame_bytes", stream.get("observed_frame_bytes")),
        "tcp_payload_bytes": summary.get("tcp_payload_bytes", stream.get("tcp_payload_bytes")),
        "average_mib_per_second": stream.get("average_observed_mib_per_second"),
        "peak_mib_per_second": stream.get("peak_observed_mib_per_second"),
        "retransmissions": errors.get("retransmission", 0) + errors.get("fast_retransmission", 0),
        "zero_window_signals": signal_count if signal_count is not None else summary.get("tcp_window_signal_count"),
        "zero_window_phase_count": phase_count,
        "zero_window_duration_seconds": round(total_window_duration, 6),
        "http_errors": http.get("http_errors"),
        "http_status_visibility": http.get("visibility"),
        "connection_resets": errors.get("reset", 0),
        "maximum_concurrent_connections_observed": stream.get("maximum_concurrent_tcp_streams_observed"),
        "connection_attempts": len(attempts) if isinstance(attempts, list) else None,
        "ipv4_attempts": attempt_summary.get("ipv4_attempts"),
        "ipv6_attempts": attempt_summary.get("ipv6_attempts"),
        "analysis_profile": json.loads((path / "manifest.json").read_text(encoding="utf-8")).get("profile") if (path / "manifest.json").is_file() else None,
    }


def write_comparison(rows: list[dict[str, Any]], output: Path) -> Path:
    output.mkdir(parents=True, exist_ok=False)
    (output / "comparison.json").write_text(json.dumps({
        "cases": rows,
        "limitations": ["Different capture filters, time ranges, capture points, offload settings, and profile versions limit direct comparison.",
                        "Unobserved HTTP or download direction metrics are null, not zero.",
                        "PCAP metadata cannot establish application-level completion or user playback."],
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    fields = list(rows[0]) if rows else ["case"]
    with (output / "comparison.csv").open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=fields)
        writer.writeheader(); writer.writerows(rows)
    lines = ["# Mitschnittvergleich", "", "| Fall | Dauer s | Frame-Byte | TCP-Payload | Ø MiB/s | Retransmissions | Zero-Window-Phasen | HTTP-Fehler |", "|---|---:|---:|---:|---:|---:|---:|---:|"]
    for row in rows:
        values = [row.get("case"), row.get("duration_seconds"), row.get("observed_frame_bytes"), row.get("tcp_payload_bytes"), row.get("average_mib_per_second"), row.get("retransmissions"), row.get("zero_window_phase_count"), row.get("http_errors")]
        lines.append("| " + " | ".join("unbekannt" if value is None else str(value) for value in values) + " |")
    lines += ["", "Ein direkter Vergleich ist nur belastbar, wenn Mitschnittpunkt, Filter, Zeitbereich, TShark-Version und Aufnahmebedingungen vergleichbar sind. Nullwerte bedeuten fehlende Beobachtung.", ""]
    (output / "COMPARISON_REPORT.md").write_text("\n".join(lines), encoding="utf-8")
    return output
