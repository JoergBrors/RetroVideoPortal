from __future__ import annotations

import ipaddress
import re


class Anonymizer:
    """Stable per-export pseudonyms; the lookup map is intentionally never serialized."""

    def __init__(self, anonymize: bool = True, include_hostnames: bool = False) -> None:
        self.enabled = anonymize
        self.include_hostnames = include_hostnames
        self._ips: dict[str, str] = {}
        self._domains: dict[str, str] = {}
        self._category_counts: dict[str, int] = {}

    def ip(self, value: str | None) -> str | None:
        if not value:
            return None
        try:
            address = ipaddress.ip_address(value)
        except ValueError:
            return None
        if not self.enabled:
            return str(address)
        if value not in self._ips:
            if address.is_loopback:
                category = "LOOPBACK"
            elif address.is_multicast:
                category = "MULTICAST"
            elif address.is_private or address.is_link_local:
                category = "PRIVATE"
            else:
                category = "PUBLIC"
            count = self._category_counts.get(category, 0) + 1
            self._category_counts[category] = count
            self._ips[value] = f"{category}_HOST_{count:03d}"
        return self._ips[value]

    def hostname(self, value: str | None) -> str | None:
        if not value:
            return None
        host = value.strip().rstrip(".").lower()
        if not host or len(host) > 253 or not re.fullmatch(r"[a-z0-9_*.-]+", host):
            return "HOSTNAME_REDACTED"
        if not self.enabled or self.include_hostnames:
            return host
        if host not in self._domains:
            self._domains[host] = f"DOMAIN_{len(self._domains) + 1:03d}"
        return self._domains[host]


def classify_service(hostname: str | None, address: str | None, port: int | None) -> str:
    host = (hostname or "").lower().rstrip(".")
    if host.endswith(".blob.core.windows.net"):
        return "AZURE_BLOB_STORAGE"
    if host.endswith(".table.core.windows.net"):
        return "AZURE_TABLE_STORAGE"
    if host.endswith(".queue.core.windows.net"):
        return "AZURE_QUEUE_STORAGE"
    if host.endswith(".file.core.windows.net"):
        return "AZURE_FILE_STORAGE"
    if host.endswith(".dfs.core.windows.net"):
        return "AZURE_DATA_LAKE_STORAGE"
    if host.endswith(".azurewebsites.net"):
        return "AZURE_APP_SERVICE"
    if host.endswith(".azureedge.net") or host.endswith(".trafficmanager.net"):
        return "AZURE_EDGE_SERVICE"
    if port in {10000, 11000}:
        return "LOCAL_AZURITE_BLOB"
    if port in {10001, 11001}:
        return "LOCAL_AZURITE_QUEUE"
    if port in {10002, 11002}:
        return "LOCAL_AZURITE_TABLE"
    try:
        ip = ipaddress.ip_address(address) if address else None
    except ValueError:
        ip = None
    if ip and (ip.is_private or ip.is_loopback or ip.is_link_local):
        if port in {8080, 5000, 5001, 7000, 7001}:
            return "LOCAL_PORTAL"
        if port in {80, 443, 445, 5432, 3306, 6379}:
            return "LOCAL_SERVICE"
    return "UNKNOWN_HTTPS_SERVICE" if port == 443 else "UNKNOWN_SERVICE"
