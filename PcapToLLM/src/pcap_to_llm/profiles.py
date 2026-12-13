from __future__ import annotations

import json
import re
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from .sanitizer import sanitize_text


SAFE_FIELDS = frozenset({
    "frame.number", "frame.time_relative", "frame.len", "frame.cap_len", "frame.protocols",
    "ip.src", "ip.dst", "ipv6.src", "ipv6.dst", "tcp.srcport", "tcp.dstport", "udp.srcport", "udp.dstport",
    "tcp.stream", "udp.stream", "tcp.flags", "tcp.len", "tcp.analysis.retransmission",
    "tcp.analysis.fast_retransmission", "tcp.analysis.duplicate_ack", "tcp.analysis.out_of_order",
    "tcp.analysis.lost_segment", "tcp.analysis.zero_window", "tcp.analysis.window_full", "tcp.analysis.ack_rtt",
    "tcp.flags.syn", "tcp.flags.fin", "tcp.flags.reset", "dns.qry.name", "dns.qry.type", "dns.flags.rcode",
    "tcp.flags.ack", "tcp.window_size_value", "tcp.analysis.window_update", "tcp.analysis.zero_window_probe",
    "tcp.analysis.zero_window_probe_ack",
    "dns.time", "dns.a", "dns.aaaa", "tls.handshake.version", "tls.handshake.type",
    "tls.alert_message.desc", "tls.handshake.extensions_server_name", "tls.handshake.extensions_alpn_str",
    "http.request.method", "http.response.code", "http.request.version", "http.content_length",
    "http.content_type", "http.content_range", "http.range", "http.accept_ranges", "http2.type", "http2.streamid",
})

CORE_FIELDS = ("frame.number", "frame.time_relative", "frame.len", "frame.cap_len", "frame.protocols")
INTERNAL_ONLY_FIELDS = ("http.request.uri", "http.host")
ANALYSIS_FIELDS = ("tcp.flags.syn", "tcp.flags.ack", "tcp.flags.reset", "tcp.window_size_value",
                   "tcp.analysis.window_full", "tcp.analysis.zero_window", "tcp.analysis.window_update",
                   "tcp.analysis.zero_window_probe", "tcp.analysis.zero_window_probe_ack",
                   "tcp.analysis.retransmission", "tcp.analysis.fast_retransmission", "tcp.len")


@dataclass(frozen=True)
class Profile:
    name: str
    description: str
    display_filter: str
    areas: tuple[str, ...]
    priorities: dict[str, int]
    event_limit: int
    packet_limit: int
    fields: tuple[str, ...]


def load_profile(name: str, profile_dir: Path) -> Profile:
    if not re.fullmatch(r"[a-z][a-z0-9-]{0,40}", name):
        raise ValueError("Ungültiger Profilname.")
    path = (profile_dir / f"{name}.json").resolve()
    if path.parent != profile_dir.resolve() or not path.is_file():
        raise ValueError(f"Analyseprofil '{name}' wurde nicht gefunden.")
    try:
        raw: dict[str, Any] = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        raise ValueError(f"Profil '{name}' ist nicht lesbar oder kein gültiges JSON.") from exc
    if not isinstance(raw, dict):
        raise ValueError(f"Profil '{name}' muss ein JSON-Objekt sein.")
    configured_fields = raw.get("fields")
    if configured_fields is not None and (not isinstance(configured_fields, list) or not all(isinstance(x, str) for x in configured_fields)):
        raise ValueError(f"Profil '{name}' enthält eine ungültige Feldliste.")
    fields = tuple(configured_fields) if configured_fields else tuple(sorted(SAFE_FIELDS))
    forbidden = sorted(set(fields) - SAFE_FIELDS)
    if forbidden:
        raise ValueError(f"Profil '{name}' enthält nicht freigegebene Exportfelder ({len(forbidden)} Feld/Felder).")
    configured_areas = raw.get("areas", [])
    if not isinstance(configured_areas, list):
        raise ValueError(f"Profil '{name}' enthält eine ungültige Bereichsliste.")
    areas = tuple(str(x) for x in configured_areas)
    supported = {"connections", "protocols", "errors", "dns", "tls", "http", "azure", "streaming", "tcp-windows", "service-analysis", "connection-failures"}
    if set(areas) - supported:
        raise ValueError(f"Profil '{name}' enthält einen unbekannten Analysebereich.")
    display_filter = raw.get("filter", "")
    if not isinstance(display_filter, str) or len(display_filter) > 2048 or "\0" in display_filter:
        raise ValueError(f"Profil '{name}' enthält einen ungültigen Wireshark-Filter.")
    limits = raw.get("limits", {})
    priority = raw.get("priority", {})
    if not isinstance(limits, dict) or not isinstance(priority, dict):
        raise ValueError(f"Profil '{name}' enthält ungültige Grenzen oder Prioritäten.")
    return Profile(
        name=name,
        description=sanitize_text(str(raw.get("description", name)))[:300],
        display_filter=display_filter.strip(),
        areas=areas,
        priorities={str(k): max(1, min(int(v), 5)) for k, v in priority.items()},
        event_limit=max(1, min(int(limits.get("events", 1000)), 100_000)),
        packet_limit=max(1, min(int(limits.get("packets", 2000)), 100_000)),
        fields=fields,
    )


def available_profiles(profile_dir: Path) -> list[str]:
    return sorted(path.stem for path in profile_dir.glob("*.json") if path.is_file())
