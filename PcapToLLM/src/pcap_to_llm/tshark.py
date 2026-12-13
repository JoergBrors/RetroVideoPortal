from __future__ import annotations

import csv
import json
import os
import re
import shutil
import struct
import subprocess
import tempfile
from dataclasses import dataclass
from pathlib import Path
from typing import Iterator

from .profiles import CORE_FIELDS, Profile
from .sanitizer import sanitize_text


class TsharkError(RuntimeError):
    pass


def find_tshark(project_root: Path) -> str | None:
    configured = os.environ.get("TSHARK_PATH")
    local_config = project_root / "config" / "local.json"
    if not configured and local_config.is_file():
        try:
            value = json.loads(local_config.read_text(encoding="utf-8"))
            configured = value.get("tshark_path") if isinstance(value, dict) else None
        except (OSError, json.JSONDecodeError):
            configured = None
    candidates = [configured, shutil.which("tshark"), r"C:\Program Files\Wireshark\tshark.exe",
                  r"C:\Program Files (x86)\Wireshark\tshark.exe"]
    for candidate in candidates:
        if candidate and Path(candidate).is_file():
            return str(Path(candidate).resolve())
    return None


@dataclass
class TsharkInventory:
    executable: str
    version: str
    fields: frozenset[str]


def _run_small(executable: str, args: list[str], timeout: int = 60) -> subprocess.CompletedProcess[str]:
    try:
        return subprocess.run([executable, *args], capture_output=True, text=True, encoding="utf-8",
                              errors="replace", timeout=timeout, check=False, shell=False)
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise TsharkError(f"TShark konnte den Prüfbefehl nicht ausführen ({type(exc).__name__}).") from exc


def inventory(executable: str) -> TsharkInventory:
    version_result = _run_small(executable, ["-v"], timeout=15)
    if version_result.returncode:
        raise TsharkError("TShark-Version konnte nicht gelesen werden.")
    version = next((line.strip() for line in version_result.stdout.splitlines() if line.startswith("TShark ")), "TShark-Version unbekannt")
    field_result = _run_small(executable, ["-G", "fields"], timeout=60)
    if field_result.returncode:
        raise TsharkError("TShark-Feldliste konnte nicht geprüft werden.")
    fields: set[str] = set()
    for line in field_result.stdout.splitlines():
        if not line.startswith("F\t"):
            continue
        parts = line.split("\t")
        for item in reversed(parts):
            if re.fullmatch(r"[a-z][a-z0-9]*(?:\.[a-z0-9_]+)+", item):
                fields.add(item)
                break
    missing_core = set(CORE_FIELDS) - fields
    if missing_core:
        raise TsharkError("Die TShark-Version fehlt erforderliche Felder: " + ", ".join(sorted(missing_core)))
    return TsharkInventory(executable, version, frozenset(fields))


def safe_stderr(text: str, source_path: Path | None = None) -> str:
    sanitized = sanitize_text(text)
    if source_path:
        sanitized = sanitized.replace(str(source_path), "[CAPTURE_FILE]").replace(str(source_path.resolve()), "[CAPTURE_FILE]")
    # TShark diagnostic details can echo custom display filters. Keep only a short safe summary.
    return " ".join(sanitized.split())[:600]


def make_filter(profile: Profile, user_filter: str | None, start_seconds: float | None,
                end_seconds: float | None, tcp_stream: int | None) -> str:
    clauses: list[str] = []
    base = user_filter.strip() if user_filter is not None else profile.display_filter
    if base:
        clauses.append(f"({base})")
    if start_seconds is not None:
        clauses.append(f"frame.time_relative >= {start_seconds:.6f}")
    if end_seconds is not None:
        clauses.append(f"frame.time_relative <= {end_seconds:.6f}")
    if tcp_stream is not None:
        clauses.append(f"tcp.stream == {tcp_stream}")
    return " and ".join(clauses)


def validate_filter(executable: str, source: Path, display_filter: str) -> None:
    if not display_filter:
        return
    # Compile/evaluate the filter against a tiny synthetic file so validation never scans a multi-GB capture.
    with tempfile.NamedTemporaryFile(prefix="pcap-to-llm-filter-", suffix=".pcap", delete=False) as handle:
        temporary_capture = Path(handle.name)
        handle.write(struct.pack("<IHHIIII", 0xA1B2C3D4, 2, 4, 0, 0, 65535, 1))
    try:
        result = _run_small(executable, ["-n", "-r", str(temporary_capture), "-Y", display_filter,
                                        "-c", "1", "-T", "fields", "-e", "frame.number"], timeout=30)
        if result.returncode:
            raise TsharkError("Wireshark-Displayfilter ist ungültig oder konnte nicht geprüft werden.")
    finally:
        temporary_capture.unlink(missing_ok=True)


class RowStream:
    def __init__(self, process: subprocess.Popen[str], stderr_file, columns: tuple[str, ...], source: Path):
        self.process = process
        self.stderr_file = stderr_file
        self.columns = columns
        self.source = source
        self._closed = False
        self.rows_read = 0

    def __iter__(self) -> Iterator[dict[str, str]]:
        reader = csv.reader(self.process.stdout, delimiter="\t", quotechar='"', escapechar="\\")
        for cells in reader:
            if not cells or len(cells) < len(self.columns):
                cells = [*cells, *([""] * (len(self.columns) - len(cells)))]
            if len(cells) > len(self.columns):
                cells = cells[:len(self.columns)]
            self.rows_read += 1
            yield dict(zip(self.columns, cells, strict=True))
        return

    def finish(self, interrupted: bool = False) -> tuple[int, str]:
        if self._closed:
            return self.process.returncode or 0, ""
        self._closed = True
        if interrupted and self.process.poll() is None:
            self.process.terminate()
        try:
            self.process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.process.kill()
            self.process.wait(timeout=5)
        if self.process.stdout:
            self.process.stdout.close()
        self.stderr_file.seek(0)
        stderr = self.stderr_file.read().decode("utf-8", errors="replace")
        self.stderr_file.close()
        return self.process.returncode or 0, safe_stderr(stderr, self.source)


def open_rows(executable: str, source: Path, display_filter: str, fields: tuple[str, ...]) -> RowStream:
    command = [executable, "-n", "-l", "-r", str(source)]
    if display_filter:
        command.extend(["-Y", display_filter])
    command.extend(["-T", "fields", "-E", "header=n", "-E", "separator=\t", "-E", "quote=d",
                    "-E", "occurrence=f", "-E", "aggregator=,", "-E", "escape=y"])
    for field in fields:
        command.extend(["-e", field])
    stderr_file = tempfile.TemporaryFile()
    try:
        process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=stderr_file, text=True,
                                   encoding="utf-8", errors="replace", bufsize=1, shell=False)
    except OSError as exc:
        stderr_file.close()
        raise TsharkError(f"TShark konnte nicht gestartet werden ({type(exc).__name__}).") from exc
    return RowStream(process, stderr_file, fields, source)
