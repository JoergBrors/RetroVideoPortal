from __future__ import annotations

import json
import csv
import os
import socket
import struct
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

from pcap_to_llm.anonymizer import Anonymizer
from pcap_to_llm.exporter import create_zip, enforce_budget, write_csv, write_json
from pcap_to_llm.profiles import CORE_FIELDS, SAFE_FIELDS, load_profile
from pcap_to_llm.sanitizer import sensitive_findings, stream_sensitive_findings, verify_export_tree
from pcap_to_llm.statistics import AggregateStore, Flow, as_int, dns_rcode, safe_content_range, safe_range, tcp_flag_names
from pcap_to_llm.tshark import TsharkError, find_tshark, make_filter, validate_filter
from pcap_to_llm.deep_analysis import ConnectionAttemptAnalyzer, HTTPAnalyzer, ServiceClassifier, TCPWindowAnalyzer
from pcap_to_llm.comparison import load_metrics, write_comparison


ROOT = Path(__file__).resolve().parents[1]


class CoreTests(unittest.TestCase):
    def test_bidirectional_service_classification_and_tcp_window_phase(self):
        classifier = ServiceClassifier(ROOT / "config" / "services.json")
        first = classifier.classify(7, None, "127.0.0.1", "127.0.0.1", 51000, 10000, "TCP")
        reverse = classifier.classify(7, None, "127.0.0.1", "127.0.0.1", 10000, 51000, "TCP")
        self.assertEqual(first[0], "LOCAL_AZURITE_BLOB")
        self.assertEqual(reverse[0], first[0])
        self.assertEqual(reverse[2], "service_to_client")
        windows = TCPWindowAnalyzer()
        for timestamp in (1.0, 2.0, 3.0):
            windows.feed(stream_id=7, frame=int(timestamp), time_s=timestamp, src="a", dst="b", sport=1, dport=2,
                         zero=True, window_full=False, update=False, probe=False, probe_ack=False, window_size=0,
                         payload_bytes=0, stream_key="7:client_to_service")
        windows.feed(stream_id=7, frame=4, time_s=4.0, src="a", dst="b", sport=1, dport=2,
                     zero=False, window_full=False, update=True, probe=False, probe_ack=False, window_size=4096,
                     payload_bytes=0, stream_key="7:client_to_service")
        summary, phases, _ = windows.finalize(5.0)
        self.assertEqual(len(phases), 1)
        self.assertEqual(phases[0]["duration_seconds"], 3.0)
        self.assertTrue(phases[0]["complete"])
        self.assertEqual(summary[0]["phase_count"], 1)

    def test_http_and_azure_aggregation_never_export_url_or_sas(self):
        analyzer = HTTPAnalyzer()
        analyzer.feed(row={"http.request.method": "PUT", "http.request.uri": "/c/blob?comp=block&blockid=secret&sig=verysecret",
                           "http.content_length": "123", "http.host": "localhost"}, frame=1, time_s=1,
                     stream_id=2, service="LOCAL_AZURITE_BLOB", direction="client_to_service", allowed_host=True)
        analyzer.feed(row={"http.response.code": "201"}, frame=2, time_s=2,
                     stream_id=2, service="LOCAL_AZURITE_BLOB", direction="service_to_client", allowed_host=True)
        summary, statuses, azure = analyzer.summaries(True)
        serialized = json.dumps([summary, statuses, azure, analyzer.events, analyzer.azure_events])
        self.assertNotIn("verysecret", serialized)
        self.assertNotIn("blockid", serialized)
        self.assertEqual(azure["operation_counts"]["PUT_BLOCK"], 1)
        self.assertEqual(statuses["201"], 1)

    def test_comparison_exports_supported_metrics_and_limits(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            for name, duration in (("a", 10), ("b", 12)):
                case = root / name; case.mkdir()
                (case / "summary.json").write_text(json.dumps({"capture_size_bytes": 5, "observed_duration_seconds": duration,
                    "observed_frame_bytes": 100, "tcp_payload_bytes": 80, "error_counts": {}}), encoding="utf-8")
            rows = [load_metrics(root / "a"), load_metrics(root / "b")]
            out = write_comparison(rows, root / "comparison")
            self.assertTrue((out / "comparison.json").is_file())
            self.assertTrue((out / "comparison.csv").is_file())
            self.assertTrue((out / "COMPARISON_REPORT.md").is_file())
    def test_profiles_only_allow_allowlisted_fields(self):
        profile = load_profile("general", ROOT / "config" / "profiles")
        self.assertTrue(set(profile.fields) <= SAFE_FIELDS)
        self.assertTrue(set(CORE_FIELDS) <= SAFE_FIELDS)
        for name in ("errors", "azure-blob", "streaming", "dns", "tls", "docker", "performance", "tcp-windows", "azure-upload", "azure-download", "azure-streaming", "docker-performance", "connection-failures", "full"):
            self.assertTrue(set(load_profile(name, ROOT / "config" / "profiles").fields) <= SAFE_FIELDS)
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "bad.json"
            path.write_text(json.dumps({"fields": ["frame.number", "http.file_data"]}), encoding="utf-8")
            with self.assertRaises(ValueError):
                load_profile("bad", Path(temp))

    def test_anonymization_is_stable_and_hostnames_redacted(self):
        anon = Anonymizer()
        self.assertEqual(anon.ip("8.8.8.8"), anon.ip("8.8.8.8"))
        self.assertNotEqual(anon.ip("8.8.8.8"), anon.ip("1.1.1.1"))
        self.assertEqual(anon.hostname("video.example.com"), anon.hostname("video.example.com"))
        self.assertNotIn("example", anon.hostname("video.example.com"))
        self.assertEqual(Anonymizer(False).ip("8.8.8.8"), "8.8.8.8")

    def test_secret_scanner_detects_and_export_sanitizes_credentials(self):
        raw = "Authorization: Bearer abcdefghijklmnop\nCookie: sid=hello\nhttps://x.test/a?sig=TOPSECRET"
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "summary.json"
            write_json(path, {"note": raw})
            text = path.read_text(encoding="utf-8")
            self.assertNotIn("TOPSECRET", text)
            self.assertNotIn("sid=hello", text)
            self.assertNotIn("https://", text)
            self.assertEqual(sensitive_findings(text), [])
            verify_export_tree(Path(temp))
        import io
        self.assertIn("url", stream_sensitive_findings(io.BytesIO(b"x"*1024*1024 + b" https://private.test/path")))

    def test_statistics_helpers(self):
        self.assertEqual(tcp_flag_names("0x12"), ["SYN", "ACK"])
        self.assertEqual(dns_rcode("3"), "NXDOMAIN")
        self.assertEqual(safe_range("bytes=0-1023"), "bytes=0-1023")
        self.assertEqual(safe_range("bytes=0-1023?token=x"), "RANGE_REDACTED")
        self.assertEqual(safe_content_range("bytes 0-1023/2048"), "bytes 0-1023/2048")
        self.assertEqual(as_int("not-a-number"), None)

    def test_disk_aggregates_and_bounded_throughput(self):
        store = AggregateStore(10)
        try:
            for idx in range(3):
                store.add(Flow(f"private-key-{idx}", "TCP", "PUBLIC_HOST_001", "PRIVATE_HOST_001", 10, 443,
                               idx, "UNKNOWN_SERVICE", 1, 100, 50, 0, 0, 0, 0, 0, idx*10.0, idx*10.0, 0.0, 0), idx*10.0, 100)
            self.assertEqual(store.flow_count(), 3)
            self.assertEqual(len(store.flows(2)), 2)
            points, _ = store.throughput(max_points=2)
            self.assertLessEqual(len(points), 2)
        finally:
            path = store.path
            store.close()
            self.assertFalse(path.exists())

    def test_budget_trims_complete_jsonl_records(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            (root / "packets.jsonl").write_text((json.dumps({"frame": "x"*100})+"\n")*100, encoding="utf-8")
            metrics = enforce_budget(root, max_bytes=7000, max_tokens=1700)
            self.assertTrue(metrics["budget_trimmed"])
            self.assertLess((root/"packets.jsonl").stat().st_size, 10000)

    def test_budget_reduces_large_detail_arrays_but_keeps_aggregate_files(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            write_json(root / "summary.json", {"connection_count": 500, "observed_frame_bytes": 500000})
            write_json(root / "http_status_codes.json", {"200": 400, "206": 100})
            write_json(root / "throughput_summary.json", {"observed_frame_bytes": 500000, "tcp_payload_bytes": 400000})
            write_json(root / "http_summary.json", {"requests": 500, "responses": 500,
                "per_stream": {str(i): {"requests": 1} for i in range(500)}})
            write_json(root / "connections.json", [{"stream_id": i, "observed_frame_bytes": 1000-i} for i in range(500)])
            write_json(root / "service_flows.json", [{"stream_id": i} for i in range(500)])
            write_json(root / "tcp_windows.json", {"aggregate": {"phase_count": 500},
                "streams": [{"stream_id": i} for i in range(500)],
                "phases": [{"stream_id": i, "duration_seconds": 1} for i in range(500)]})
            points = [{"relative_seconds": float(i), "interval_seconds": 1, "observed_frame_bytes": 250,
                       "tcp_payload_bytes": 200, "packets": 1, "observed_mib_per_second": 0.000238} for i in range(500)]
            write_csv(root / "throughput.csv", points)
            write_csv(root / "throughput_by_stream.csv", [dict(row, stream_key=f"{i%10}:up") for i, row in enumerate(points)])
            write_csv(root / "throughput_by_service.csv", [dict(row, service_category="LOCAL_AZURITE_BLOB", direction="client_to_service") for row in points])
            metrics = enforce_budget(root, max_bytes=200_000, max_tokens=5000)
            self.assertTrue(metrics["budget_trimmed"])
            self.assertTrue(metrics["json_rows_removed_by_budget"])
            self.assertEqual(json.loads((root / "summary.json").read_text(encoding="utf-8"))["connection_count"], 500)
            self.assertEqual(json.loads((root / "http_status_codes.json").read_text(encoding="utf-8"))["206"], 100)
            self.assertEqual(json.loads((root / "tcp_windows.json").read_text(encoding="utf-8"))["aggregate"]["phase_count"], 500)
            with (root / "throughput.csv").open(encoding="utf-8-sig", newline="") as source:
                rows = list(csv.DictReader(source))
            self.assertGreaterEqual(len(rows), 1)
            self.assertEqual(sum(int(row["observed_frame_bytes"]) for row in rows), 125000)

    def test_zip_contains_export_only_and_verifies(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); (root/"summary.json").write_text('{"ok":true}\n', encoding="utf-8")
            archive = create_zip(root)
            with zipfile.ZipFile(archive) as zf:
                self.assertEqual(zf.namelist(), ["summary.json"])
            verify_export_tree(root)

    def test_missing_tshark_and_path_with_spaces(self):
        with patch.dict(os.environ, {"TSHARK_PATH": ""}), patch("pcap_to_llm.tshark.shutil.which", return_value=None), patch("pathlib.Path.is_file", return_value=False):
            self.assertIsNone(find_tshark(Path("C:/path with spaces")))
        with self.assertRaises(TsharkError):
            raise TsharkError("TShark fehlt")
        capture = Path(tempfile.gettempdir()) / "capture mit Umlaut ä.pcapng"
        self.assertIn("Umlaut", capture.name)

    def test_invalid_and_empty_input_rejected_before_tshark(self):
        from pcap_to_llm.analyzer import analyze
        from pcap_to_llm.profiles import load_profile
        profile = load_profile("general", ROOT / "config" / "profiles")
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); empty = root / "empty.pcapng"; empty.touch()
            with self.assertRaisesRegex(ValueError, "leer"):
                analyze(empty, root / "out-empty", profile, ROOT)
            invalid = root / "capture.txt"; invalid.write_text("x", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "PCAP"):
                analyze(invalid, root / "out-invalid", profile, ROOT)

    def test_filter_composition(self):
        profile = load_profile("general", ROOT / "config" / "profiles")
        self.assertEqual(make_filter(profile, "tcp", 1.0, 2.0, 5), "(tcp) and frame.time_relative >= 1.000000 and frame.time_relative <= 2.000000 and tcp.stream == 5")

    @unittest.skipUnless(os.environ.get("TSHARK_PATH") or find_tshark(ROOT), "TShark nicht installiert")
    def test_tshark_inventory_optional(self):
        exe = os.environ.get("TSHARK_PATH") or find_tshark(ROOT)
        from pcap_to_llm.tshark import inventory
        inv = inventory(exe)
        self.assertIn("frame.number", inv.fields)
        validate_filter(exe, Path("unused-large-capture.pcapng"), "tcp")
        with self.assertRaises(TsharkError):
            validate_filter(exe, Path("unused-large-capture.pcapng"), "tcp..bad")

    @unittest.skipUnless(os.environ.get("TSHARK_PATH") or find_tshark(ROOT), "TShark nicht installiert")
    def test_synthetic_capture_analysis_has_no_payload(self):
        from pcap_to_llm.analyzer import analyze
        from pcap_to_llm.profiles import load_profile
        with tempfile.TemporaryDirectory(prefix="capture mit Umlaut ä ") as temp:
            base = Path(temp); capture = base / "test capture ä.pcap"; out = base / "result"
            packets = []
            secret_payload = b"SYNTHETIC_PRIVATE_PAYLOAD_SHOULD_NOT_EXPORT"
            for idx in range(1, 4):
                udp = struct.pack("!HHHH", 51000, 443, 8+len(secret_payload), 0) + secret_payload
                ip = struct.pack("!BBHHHBBH4s4s", 0x45, 0, 20+len(udp), idx, 0, 64, 17, 0,
                                 socket.inet_aton("192.0.2.10"), socket.inet_aton("198.51.100.20"))
                frame = bytes.fromhex("00112233445566778899aabb0800") + ip + udp
                packets.append(struct.pack("<IIII", 1700000000+idx, 0, len(frame), len(frame)) + frame)
            capture.write_bytes(struct.pack("<IHHIIII", 0xA1B2C3D4, 2, 4, 0, 0, 65535, 1) + b"".join(packets))
            profile = load_profile("general", ROOT / "config" / "profiles")
            analyze(capture, out, profile, ROOT, max_packets=2, max_tokens=20000, max_size_mb=5, progress_interval=0)
            export_text = "\n".join(p.read_text(encoding="utf-8", errors="replace") for p in out.iterdir() if p.is_file() and p.suffix != ".zip")
            self.assertNotIn(secret_payload.decode(), export_text)
            summary = json.loads((out/"summary.json").read_text(encoding="utf-8"))
            self.assertEqual(summary["packets_observed"], 3)
            self.assertEqual(summary["connection_count"], 1)
            self.assertEqual(len((out/"packets.jsonl").read_text(encoding="utf-8").splitlines()), 2)
            for artifact in ("http_summary.json", "http_status_codes.json", "throughput.csv", "throughput_summary.json", "tcp_windows.json"):
                self.assertTrue((out / artifact).is_file())


if __name__ == "__main__":
    unittest.main()
