#!/usr/bin/env python3
"""Download Binance public hourly archives and write close-stamped CSVs.

Standard library only. Prices stay as the archive's decimal strings.
Timestamps in the CSV are candle close times in Unix milliseconds.
"""

from __future__ import annotations

import csv
import hashlib
import sys
import urllib.request
import zipfile
from pathlib import Path

BASE = "https://data.binance.vision/data/spot/monthly/klines"
SYMBOLS = ("SOLUSDT", "BTCUSDT")
INTERVAL = "1h"
HOUR_MS = 3_600_000


def months() -> list[str]:
    out: list[str] = []
    for year in range(2022, 2027):
        start = 12 if year == 2022 else 1
        end = 11 if year == 2026 else 12
        for month in range(start, end + 1):
            out.append(f"{year}-{month:02d}")
    return out


def download(url: str, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    with urllib.request.urlopen(url, timeout=60) as response:
        dest.write_bytes(response.read())


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def close_ms(raw: str) -> int:
    stamp = int(raw)
    if stamp > 10**14:
        if stamp % 1000 != 0:
            raise SystemExit(f"microsecond timestamp is not a whole millisecond: {raw}")
        open_ms = stamp // 1000
    else:
        open_ms = stamp
    return open_ms + HOUR_MS


def main() -> int:
    root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("data")
    raw = root / "raw"
    csv_dir = root / "csv"
    csv_dir.mkdir(parents=True, exist_ok=True)
    checksum_lines: list[str] = []

    for symbol in SYMBOLS:
        rows: list[tuple[int, str, str, str, str, str]] = []
        previous: int | None = None
        for ym in months():
            name = f"{symbol}-{INTERVAL}-{ym}.zip"
            url = f"{BASE}/{symbol}/{INTERVAL}/{name}"
            archive = raw / name
            checksum_path = raw / f"{name}.CHECKSUM"
            if not archive.exists():
                download(url, archive)
            if not checksum_path.exists():
                download(url + ".CHECKSUM", checksum_path)
            expected = checksum_path.read_text(encoding="utf-8").strip().split()[0].lower()
            actual = sha256(archive)
            if actual != expected:
                raise SystemExit(f"checksum mismatch for {name}: {actual} != {expected}")
            checksum_lines.append(f"{actual}  {name}")
            with zipfile.ZipFile(archive) as zipped:
                text = zipped.read(zipped.namelist()[0]).decode("utf-8")
            for line in text.splitlines():
                if not line or line.startswith("open"):
                    continue
                parts = line.split(",")
                stamp = close_ms(parts[0])
                if previous is not None and stamp <= previous:
                    raise SystemExit(f"{symbol} timestamps are not increasing at {stamp}")
                previous = stamp
                rows.append((stamp, parts[1], parts[2], parts[3], parts[4], parts[5]))
        out = csv_dir / f"{symbol}-1h.csv"
        with out.open("w", encoding="utf-8", newline="") as handle:
            writer = csv.writer(handle, lineterminator="\n")
            writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
            writer.writerows(rows)
        digest = sha256(out)
        checksum_lines.append(f"{digest}  {out.name}")
        print(f"{symbol} bars={len(rows)} sha256={digest}")

    (root / "archive-checksums.txt").write_text("\n".join(checksum_lines) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
