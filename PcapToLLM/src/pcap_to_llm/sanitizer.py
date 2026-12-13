from __future__ import annotations

import json
import re
import zipfile
import codecs
from pathlib import Path
from typing import Any


_SECRET_VALUE = re.compile(
    r"(?i)(\b(?:sig|sv|se|sp|st|sr|skoid|sktid|skt|ske|sks|skv|access_token|refresh_token|client_secret|password|accountkey|sharedaccesssignature)\s*=\s*)[^&\s\"'<>]+"
)
_AUTH_LINE = re.compile(r"(?im)^\s*(?:authorization|proxy-authorization|cookie|set-cookie)\s*[:=].*$")
_BEARER = re.compile(r"(?i)\bBearer\s+[A-Za-z0-9._~+/-]+=*")
_URL = re.compile(r"(?i)\bhttps?://[^\s\"'<>]+")
_EMAIL = re.compile(r"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", re.I)
_WINDOWS_PATH = re.compile(r"(?i)\b[A-Z]:\\[^\s\"'<>]+")
_JWT = re.compile(r"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b")


def sanitize_text(text: str) -> str:
    text = _AUTH_LINE.sub("[SENSITIVE_HEADER_REMOVED]", text)
    text = _BEARER.sub("[TOKEN_REMOVED]", text)
    text = _SECRET_VALUE.sub(r"\1[REDACTED]", text)
    text = _JWT.sub("[TOKEN_REMOVED]", text)
    text = _URL.sub("[URL_REMOVED]", text)
    text = _EMAIL.sub("[EMAIL_REMOVED]", text)
    text = _WINDOWS_PATH.sub("[PATH_REMOVED]", text)
    return text


def sanitize_value(value: Any) -> Any:
    if isinstance(value, str):
        return sanitize_text(value)
    if isinstance(value, list):
        return [sanitize_value(item) for item in value]
    if isinstance(value, tuple):
        return [sanitize_value(item) for item in value]
    if isinstance(value, dict):
        return {sanitize_text(str(key)): sanitize_value(item) for key, item in value.items()}
    return value


def sensitive_findings(text: str) -> list[str]:
    """Return rule names only; never return the matched secret or surrounding text."""
    findings: list[str] = []
    checks = (
        ("credential_parameter", _SECRET_VALUE),
        ("authorization_or_cookie_header", _AUTH_LINE),
        ("bearer_token", _BEARER),
        ("jwt_like_token", _JWT),
        ("url", _URL),
        ("email_address", _EMAIL),
        ("absolute_windows_path", _WINDOWS_PATH),
    )
    for label, pattern in checks:
        if pattern.search(text):
            findings.append(label)
    return findings


def stream_sensitive_findings(stream) -> list[str]:
    decoder = codecs.getincrementaldecoder("utf-8")("strict")
    carry = ""
    findings: set[str] = set()
    while chunk := stream.read(1024 * 1024):
        text = carry + decoder.decode(chunk)
        findings.update(sensitive_findings(text))
        carry = text[-8192:]
    text = carry + decoder.decode(b"", final=True)
    findings.update(sensitive_findings(text))
    return sorted(findings)


def verify_export_tree(root: Path) -> None:
    for path in sorted(root.rglob("*")):
        if path.is_dir():
            continue
        if path.suffix.lower() in {".pcap", ".pcapng", ".cap", ".sqlite", ".db"}:
            raise ValueError(f"Export enthält einen unzulässigen Dateityp: {path.name}")
        if path.suffix.lower() == ".zip":
            with zipfile.ZipFile(path) as archive:
                for member in archive.infolist():
                    if member.is_dir():
                        continue
                    if Path(member.filename).suffix.lower() in {".pcap", ".pcapng", ".cap", ".sqlite", ".db"}:
                        raise ValueError("ZIP-Prüfung abgebrochen: unzulässiger Rohdaten-/Datenbankeintrag.")
                    with archive.open(member) as stream:
                        content = stream.read(20 * 1024 * 1024 + 1)
                    if len(content) > 20 * 1024 * 1024:
                        raise ValueError("ZIP-Eintrag überschreitet die Sicherheitsprüfgrenze.")
                    findings = sensitive_findings(content.decode("utf-8", errors="replace"))
                    if findings:
                        raise ValueError(f"Sicherheitsprüfung blockiert ZIP-Eintrag '{Path(member.filename).name}': {', '.join(findings)}")
            continue
        try:
            with path.open("rb") as stream:
                findings = stream_sensitive_findings(stream)
        except UnicodeDecodeError as exc:
            raise ValueError(f"Exportdatei ist nicht UTF-8-kodiert: {path.name}") from exc
        if findings:
            raise ValueError(f"Sicherheitsprüfung blockiert Exportdatei '{path.name}': {', '.join(findings)}")


def compact_json(value: Any) -> str:
    return json.dumps(sanitize_value(value), ensure_ascii=False, separators=(",", ":"))
