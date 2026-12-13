from __future__ import annotations

import argparse
import json
import sys
import tempfile
from datetime import datetime
from pathlib import Path

from .analyzer import analyze
from .comparison import load_metrics, write_comparison
from .profiles import SAFE_FIELDS, available_profiles, load_profile
from .tshark import TsharkError, find_tshark, inventory


def _root() -> Path:
    # Installed editable package location: project root is three levels above this module.
    return Path(__file__).resolve().parents[2]


def _defaults() -> dict[str, object]:
    try:
        value = json.loads((_root() / "config" / "defaults.json").read_text(encoding="utf-8"))
        return value if isinstance(value, dict) else {}
    except (OSError, json.JSONDecodeError):
        return {}


def parser() -> argparse.ArgumentParser:
    defaults = _defaults()
    p = argparse.ArgumentParser(prog="pcap-to-llm", description="Lokaler, anonymisierender PCAP/PCAPNG-Metadatenexport.")
    p.add_argument("--input", type=Path)
    p.add_argument("--compare", nargs="+", type=Path, help="Vergleicht Analyseordner oder mehrere PCAP/PCAPNG-Dateien.")
    p.add_argument("--output", type=Path)
    p.add_argument("--profile", default=str(defaults.get("profile", "general")))
    p.add_argument("--filter")
    p.add_argument("--max-packets", type=int, default=int(defaults.get("max_packets", 2000)))
    p.add_argument("--budget-mode", choices=("compact", "standard", "detailed", "extended", "unlimited"),
                   default=str(defaults.get("budget_mode", "standard")))
    p.add_argument("--max-tokens", type=int, default=None, help="Explizites Tokenlimit; überschreibt --budget-mode (0 = unbegrenzt).")
    p.add_argument("--max-size-mb", type=int, default=int(defaults.get("max_size_mb", 5)))
    p.add_argument("--start-seconds", type=float)
    p.add_argument("--end-seconds", type=float)
    p.add_argument("--tcp-stream", type=int)
    p.add_argument("--anonymize", action=argparse.BooleanOptionalAction, default=bool(defaults.get("anonymize", True)))
    p.add_argument("--include-hostnames", action="store_true", default=bool(defaults.get("include_hostnames", False)))
    p.add_argument("--create-zip", action="store_true", default=bool(defaults.get("create_zip", False)))
    p.add_argument("--open-output", action="store_true")
    p.add_argument("--verbose", action="store_true")
    p.add_argument("--check", action="store_true", help="Python-, Profil- und TShark-Umgebung anzeigen.")
    p.add_argument("--list-profiles", action="store_true")
    p.add_argument("--progress-interval", type=int, default=int(defaults.get("progress_interval", 10000)))
    p.add_argument("--max-streams", type=int, default=int(defaults.get("max_streams", 5000)))
    p.add_argument("--bucket-seconds", type=float, choices=(0.1, 0.25, 0.5, 1.0, 5.0, 10.0), default=float(defaults.get("bucket_seconds", 1)))
    return p


def main(argv: list[str] | None = None) -> int:
    args = parser().parse_args(argv)
    root = _root()
    profile_dir = root / "config" / "profiles"
    if args.list_profiles:
        print("\n".join(available_profiles(profile_dir))); return 0
    if args.check:
        exe = find_tshark(root)
        if not exe: raise TsharkError("TShark fehlt. Installiere Wireshark oder setze TSHARK_PATH.")
        inv = inventory(exe)
        missing_optional = sorted(SAFE_FIELDS - inv.fields)
        print(json.dumps({"python": sys.version.split()[0], "tshark_path": exe, "tshark_version": inv.version,
                          "available_profiles": available_profiles(profile_dir), "unavailable_optional_fields": missing_optional}, ensure_ascii=False, indent=2))
        return 0
    if args.compare:
        captures = [item.expanduser().resolve(strict=True) for item in args.compare]
        if len(captures) < 2: parser().error("--compare benötigt mindestens zwei Fälle.")
        rows = []
        with tempfile.TemporaryDirectory(prefix="pcap-compare-") as temp_dir:
            temp_root = Path(temp_dir)
            for index, item in enumerate(captures):
                if item.is_dir() and (item / "summary.json").is_file():
                    rows.append(load_metrics(item))
                elif item.is_file() and item.suffix.lower() in {".pcap", ".pcapng", ".cap"}:
                    analysis_dir = temp_root / f"case-{index}"
                    profile = load_profile("performance", profile_dir)
                    analyze(item, analysis_dir, profile, root, max_packets=200, max_tokens=None,
                            max_size_mb=100, progress_interval=0)
                    row = load_metrics(analysis_dir)
                    row["case"] = item.name
                    rows.append(row)
                else:
                    parser().error(f"Vergleichsfall ist weder Analyseordner noch PCAP-Datei: {item.name}")
            destination = args.output or root / "output" / f"comparison_{datetime.now().strftime('%Y%m%d_%H%M%S')}"
            write_comparison(rows, destination.expanduser().resolve())
            print(f"Mitschnittvergleich erstellt: {destination}")
        return 0
    if args.input is None:
        parser().error("--input ist erforderlich (oder --check / --list-profiles).")
    profile = load_profile(args.profile, profile_dir)
    source = args.input.expanduser().resolve()
    budget_limits = {"compact": 5000, "standard": 20000, "detailed": 50000, "extended": 100000, "unlimited": None}
    max_tokens = None if args.max_tokens == 0 else (args.max_tokens if args.max_tokens is not None else budget_limits[args.budget_mode])
    if args.verbose:
        exe = find_tshark(root)
        available = inventory(exe) if exe else None
        print(f"Profil: {profile.name} | Eingabegröße: {source.stat().st_size:,} Byte | "
              f"Exportfelder: {len(profile.fields)} | TShark: {available.version if available else 'nicht gefunden'}")
    output = args.output
    if output is None:
        base = root / "output" / f"{source.stem}_{args.profile}"
        output = base
        suffix = 2
        while output.exists():
            output = base.with_name(f"{base.name}_{suffix}")
            suffix += 1
    result = analyze(source, output, profile, root, user_filter=args.filter, max_packets=args.max_packets,
                     max_tokens=max_tokens, max_size_mb=args.max_size_mb, start_seconds=args.start_seconds,
                     end_seconds=args.end_seconds, tcp_stream=args.tcp_stream, anonymize=args.anonymize,
                     include_hostnames=args.include_hostnames, create_zip_file=args.create_zip,
                     progress_interval=args.progress_interval, max_streams=args.max_streams, bucket_seconds=args.bucket_seconds)
    if args.open_output:
        import os
        if os.name == "nt": os.startfile(str(result))  # type: ignore[attr-defined]
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (ValueError, TsharkError, OSError) as exc:
        print(f"Fehler: {exc}", file=sys.stderr)
        raise SystemExit(2)
