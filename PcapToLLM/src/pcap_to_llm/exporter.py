from __future__ import annotations

import csv
import codecs
import json
import math
import os
import tempfile
import zipfile
from pathlib import Path
from typing import Any, Iterable

from .sanitizer import compact_json, sanitize_value


def write_json(path: Path, value: Any) -> None:
    path.write_text(json.dumps(sanitize_value(value), ensure_ascii=False, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def write_jsonl(path: Path, records: Iterable[dict[str, Any]]) -> int:
    count = 0
    with path.open("w", encoding="utf-8", newline="\n") as stream:
        for item in records:
            stream.write(compact_json(item) + "\n")
            count += 1
    return count


def write_csv(path: Path, rows: list[dict[str, Any]]) -> None:
    fields = list(dict.fromkeys(key for row in rows for key in row)) or ["relative_seconds"]
    with path.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=fields, extrasaction="ignore")
        writer.writeheader()
        writer.writerows(rows)


def _export_files(root: Path) -> list[Path]:
    return sorted(path for path in root.rglob("*") if path.is_file() and path.name != "llm_export.zip")


def _measures(paths: list[Path]) -> tuple[int, int]:
    byte_count = 0
    chars = 0
    for path in paths:
        decoder = codecs.getincrementaldecoder("utf-8")("replace")
        byte_count += path.stat().st_size
        with path.open("rb") as stream:
            while chunk := stream.read(1024 * 1024):
                chars += len(decoder.decode(chunk))
            chars += len(decoder.decode(b"", final=True))
    token_estimate = math.ceil(chars / 3.5)
    return byte_count, token_estimate


def measure_export(root: Path) -> tuple[int, int]:
    """Return current uncompressed export bytes and estimated tokens, excluding the ZIP wrapper."""
    return _measures(_export_files(root))


def _trim_jsonl(path: Path, fraction: float = 0.1) -> int:
    if not path.exists():
        return 0
    with path.open("rb") as stream:
        line_count = sum(1 for _ in stream)
    if not line_count:
        return 0
    keep = max(1, int(line_count * (1.0 - min(0.95, max(0.1, fraction)))))
    if keep == line_count:
        return 0
    temp_name = None
    try:
        with tempfile.NamedTemporaryFile(mode="wb", dir=path.parent, prefix=".trim-", delete=False) as target:
            temp_name = target.name
            with path.open("rb") as source:
                # Sample the full timeline so the retained examples are representative.
                chosen = {round(i * (line_count - 1) / max(1, keep - 1)) for i in range(keep)}
                for index, line in enumerate(source):
                    if index in chosen:
                        target.write(line)
        os.replace(temp_name, path)
    finally:
        if temp_name and os.path.exists(temp_name):
            os.unlink(temp_name)
    return line_count - keep


def _coarsen_throughput(path: Path) -> int:
    if not path.exists(): return 0
    with path.open("r", encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream)
        rows = list(reader)
        fields = reader.fieldnames or []
    if len(rows) <= 1: return 0
    merged = []
    for offset in range(0, len(rows), 2):
        group = rows[offset:offset+2]
        first = group[0]
        frame_bytes = sum(int(float(row.get("observed_frame_bytes") or 0)) for row in group)
        payload = sum(int(float(row.get("tcp_payload_bytes") or 0)) for row in group)
        packets = sum(int(float(row.get("packets") or 0)) for row in group)
        interval = max(0.0, float(group[-1].get("relative_seconds") or 0) + float(group[-1].get("interval_seconds") or 0)
                       - float(first.get("relative_seconds") or 0))
        first["observed_frame_bytes"] = frame_bytes
        first["tcp_payload_bytes"] = payload
        first["packets"] = packets
        first["interval_seconds"] = interval
        first["observed_mib_per_second"] = round(frame_bytes / interval / (1024 * 1024), 6) if interval else 0
        merged.append(first)
    with path.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=fields, extrasaction="ignore")
        writer.writeheader(); writer.writerows(merged)
    return len(rows)-len(merged)


def _coarsen_grouped_csv(path: Path, group_fields: tuple[str, ...]) -> int:
    """Merge adjacent points within each stream/service group without dropping totals."""
    if not path.exists(): return 0
    with path.open("r", encoding="utf-8-sig", newline="") as source:
        reader = csv.DictReader(source)
        fields = reader.fieldnames or []
        rows = list(reader)
    required = {"relative_seconds", "interval_seconds", "observed_frame_bytes", "tcp_payload_bytes", "packets"}
    if len(rows) <= 1 or not required.issubset(fields): return 0
    groups: dict[tuple[str, ...], list[dict[str, str]]] = {}
    for row in rows:
        groups.setdefault(tuple(row.get(name, "") for name in group_fields), []).append(row)
    output: list[dict[str, str]] = []
    for group in groups.values():
        group.sort(key=lambda row: float(row.get("relative_seconds") or 0))
        for offset in range(0, len(group), 2):
            pair = group[offset:offset+2]
            first, last = pair[0], pair[-1]
            if len(pair) == 1:
                output.append(first); continue
            frame_bytes = sum(int(float(row.get("observed_frame_bytes") or 0)) for row in pair)
            payload = sum(int(float(row.get("tcp_payload_bytes") or 0)) for row in pair)
            packets = sum(int(float(row.get("packets") or 0)) for row in pair)
            interval = max(0.0, float(last.get("relative_seconds") or 0) + float(last.get("interval_seconds") or 0)
                           - float(first.get("relative_seconds") or 0))
            first["observed_frame_bytes"] = str(frame_bytes)
            first["tcp_payload_bytes"] = str(payload)
            first["packets"] = str(packets)
            first["interval_seconds"] = str(interval)
            if "observed_mib_per_second" in fields:
                first["observed_mib_per_second"] = str(round(frame_bytes / interval / (1024*1024), 6) if interval else 0)
            output.append(first)
    output.sort(key=lambda row: (tuple(row.get(name, "") for name in group_fields), float(row.get("relative_seconds") or 0)))
    if len(output) >= len(rows): return 0
    with path.open("w", encoding="utf-8-sig", newline="") as target:
        writer = csv.DictWriter(target, fieldnames=fields, extrasaction="ignore")
        writer.writeheader(); writer.writerows(output)
    return len(rows)-len(output)


def _trim_csv(path: Path, fraction: float = 0.1) -> int:
    if not path.exists(): return 0
    with path.open("r", encoding="utf-8-sig", newline="") as source:
        reader = csv.DictReader(source)
        fields = reader.fieldnames or []
        rows = list(reader)
    if len(rows) <= 1: return 0
    keep = max(1, int(len(rows) * (1.0 - min(0.95, max(0.1, fraction)))))
    # Keep examples across the whole time range (or across stream/service groups).
    indices = sorted({round(i*(len(rows)-1)/max(1, keep-1)) for i in range(keep)})
    chosen = [rows[index] for index in indices]
    with path.open("w", encoding="utf-8-sig", newline="") as target:
        writer = csv.DictWriter(target, fieldnames=fields, extrasaction="ignore")
        writer.writeheader(); writer.writerows(chosen)
    return len(rows)-len(chosen)


def _trim_json(path: Path, fraction: float = 0.1) -> int:
    if not path.exists(): return 0
    try:
        value = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return 0
    removed = 0

    def sampled(items: list[Any], preserve_first: bool = False) -> list[Any]:
        nonlocal removed
        if len(items) <= 1: return items
        keep = max(1, int(len(items) * (1.0 - min(0.95, max(0.1, fraction)))))
        if preserve_first:
            result = items[:keep]
        else:
            indexes = sorted({round(i*(len(items)-1)/max(1, keep-1)) for i in range(keep)})
            result = [items[i] for i in indexes]
        removed += len(items)-len(result)
        return result

    if isinstance(value, list):
        value = sampled(value, path.name in {"connections.json", "service_flows.json", "connection_attempts.json"})
    elif isinstance(value, dict):
        # Preserve scalar aggregates; trim only event/example collections.
        for key in ("phases", "streams", "events", "examples"):
            if isinstance(value.get(key), list):
                value[key] = sampled(value[key], preserve_first=(key == "streams"))
        if isinstance(value.get("per_stream"), dict) and len(value["per_stream"]) > 1:
            per_stream = value["per_stream"]
            keep = max(1, int(len(per_stream) * (1.0 - min(0.95, max(0.1, fraction)))))
            ordered = sorted(per_stream.items(), key=lambda item: (-int(item[1].get("requests", 0)), item[0]))
            value["per_stream"] = dict(ordered[:keep])
            removed += len(per_stream)-keep
        elif isinstance(value.get("per_stream"), dict) and value["per_stream"]:
            value["per_stream"] = {}
            removed += 1
    if removed:
        path.write_text(json.dumps(value, ensure_ascii=False, indent=2, sort_keys=True)+"\n", encoding="utf-8")
    return removed


def enforce_budget(root: Path, max_bytes: int, max_tokens: int | None, priorities: dict[str, int] | None = None) -> dict[str, Any]:
    """Adapt detail records while keeping P0 statistical files and HTTP summaries intact."""
    allowed_bytes = max_bytes
    allowed_tokens = max_tokens
    priority = priorities or {}
    file_priorities = {
        "packets.jsonl": max(3, priority.get("packets", 5)),
        "dns.jsonl": 2, "tls.jsonl": 2, "http.jsonl": 2,
        "errors.jsonl": 2, "http_requests.jsonl": 2, "azure_operations.jsonl": 1,
        "tcp_window_events.jsonl": 2,
    }
    detail_priorities = {
        "packets.jsonl": 5, "throughput_by_stream.csv": 5, "throughput_by_service.csv": 4,
        "connections.json": 4, "service_flows.json": 4, "connection_attempts.json": 4,
        "tcp_windows.csv": 4, "tcp_windows.json": 3, "http_requests.jsonl": 3,
        "http_summary.json": 3,
        "azure_operations.json": 3, "tcp_window_events.jsonl": 3,
        "dns.jsonl": 2, "tls.jsonl": 2, "http.jsonl": 2, "errors.jsonl": 2,
        "azure_operations.jsonl": 3,
    }
    low_priority = sorted(detail_priorities, key=lambda name: (detail_priorities[name], name))
    records_removed: dict[str, int] = {}
    json_rows_removed: dict[str, int] = {}
    csv_rows_removed: dict[str, int] = {}
    coarsened_points = 0
    while True:
        paths = _export_files(root)
        byte_count, token_estimate = _measures(paths)
        if byte_count <= allowed_bytes and (allowed_tokens is None or token_estimate <= allowed_tokens):
            break
        merged = _coarsen_throughput(root / "throughput.csv")
        if merged:
            coarsened_points += merged
            continue
        grouped_merged = _coarsen_grouped_csv(root / "throughput_by_stream.csv", ("stream_key",))
        grouped_merged += _coarsen_grouped_csv(root / "throughput_by_service.csv", ("service_category", "direction"))
        if grouped_merged:
            coarsened_points += grouped_merged
            continue
        changed = False
        # Estimate how aggressively the next detail reduction should run. This
        # avoids dozens of tiny rewrite passes for large captures and strict budgets.
        excess = max(byte_count / max(1, allowed_bytes),
                     token_estimate / max(1, allowed_tokens) if allowed_tokens is not None else 1.0)
        trim_fraction = min(0.95, max(0.1, 1.0 - 0.8 / excess))
        for name in low_priority:
            path = root / name
            if path.exists() and path.stat().st_size:
                if path.suffix == ".jsonl":
                    removed = _trim_jsonl(path, trim_fraction)
                    records_removed[name] = records_removed.get(name, 0) + removed
                elif path.suffix == ".json":
                    removed = _trim_json(path, trim_fraction)
                    json_rows_removed[name] = json_rows_removed.get(name, 0) + removed
                elif path.suffix == ".csv":
                    removed = _trim_csv(path, trim_fraction)
                    csv_rows_removed[name] = csv_rows_removed.get(name, 0) + removed
                if removed:
                    changed = True
                    break
        if not changed:
            raise ValueError("Pflichtinformationen überschreiten das Exportlimit; erhöhen Sie -MaxTokens oder -MaxSizeMB.")
    return {"measured_bytes": byte_count, "estimated_tokens": token_estimate,
            "max_bytes": allowed_bytes, "max_tokens": allowed_tokens,
            "records_removed_by_budget": records_removed, "throughput_points_merged": coarsened_points,
            "json_rows_removed_by_budget": json_rows_removed, "csv_rows_removed_by_budget": csv_rows_removed,
            "budget_trimmed": bool(records_removed or json_rows_removed or csv_rows_removed or coarsened_points),
            "token_estimate_method": "Längenheuristik: UTF-8-Textzeichen geteilt durch 3,5; keine Modell-Tokenizer-Abfrage."}


def create_zip(root: Path) -> Path:
    destination = root / "llm_export.zip"
    with zipfile.ZipFile(destination, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for path in _export_files(root):
            archive.write(path, arcname=path.relative_to(root).as_posix())
    return destination
