#!/usr/bin/env python3
"""Build btcusdt-1h.csv from the 36 Binance monthly archive ZIPs.

Verifies every ZIP against data-checksums.txt (SHA-256), merges the
monthly CSVs keeping timestamp/open/high/low/close/volume, normalizes
microsecond timestamps (2025 archives) to milliseconds, and asserts the
dataset shape the backtest used: 26,303 hourly bars from
2023-01-01T00:00Z to 2025-12-31T23:00Z with exactly one missing candle
(2023-03-24T13:00Z, absent at the source; nothing is interpolated).

Usage (from the repository root):

    python3 examples/community/forfito10-macd-thrust/build-data.py \
        --zip-dir ./data-downloads --output ./btcusdt-1h.csv

Defaults: --zip-dir is the current directory, --output is
./btcusdt-1h.csv, and the checksum file is data-checksums.txt next to
this script.
"""

import argparse
import csv
import hashlib
import io
import sys
import zipfile
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
EXPECTED_BARS = 26_303
HOUR_MS = 3_600_000
FIRST_MS = 1_672_531_200_000  # 2023-01-01T00:00:00Z
LAST_MS = 1_767_222_000_000  # 2025-12-31T23:00:00Z
GAP_MS = 1_679_662_800_000  # 2023-03-24T13:00:00Z, missing at the source


def fail(message: str) -> int:
    print(f"build-data: error: {message}", file=sys.stderr)
    return 1


def iso(ms: int) -> str:
    return datetime.fromtimestamp(ms / 1000, tz=timezone.utc).strftime(
        "%Y-%m-%dT%H:%M:%SZ"
    )


def normalize_timestamp(raw: str) -> int:
    ts = int(raw)
    if len(raw) == 16:  # microseconds (2025 monthly archives)
        if ts % 1000 != 0:
            raise ValueError(f"microsecond timestamp not on a millisecond: {raw}")
        ts //= 1000
    elif len(raw) != 13:
        raise ValueError(f"unexpected timestamp width {len(raw)}: {raw}")
    return ts


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zip-dir", default=".", help="directory holding the 36 ZIPs")
    parser.add_argument("--output", default="./btcusdt-1h.csv")
    parser.add_argument("--checksums", default=str(HERE / "data-checksums.txt"))
    args = parser.parse_args()

    zip_dir = Path(args.zip_dir)
    expected = {}
    for line in Path(args.checksums).read_text().splitlines():
        line = line.strip()
        if not line:
            continue
        digest, name = line.split()
        expected[name] = digest
    if len(expected) != 36:
        return fail(f"expected 36 checksums, found {len(expected)}")

    rows = []
    for name in sorted(expected):
        path = zip_dir / name
        if not path.is_file():
            return fail(f"missing archive: {path}")
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        if digest != expected[name]:
            return fail(f"SHA-256 mismatch for {name}: {digest} != {expected[name]}")
        with zipfile.ZipFile(path) as archive:
            members = archive.namelist()
            if len(members) != 1:
                return fail(f"{name}: expected 1 CSV member, found {members}")
            text = archive.read(members[0]).decode("utf-8")
        for fields in csv.reader(io.StringIO(text)):
            if len(fields) < 6:
                return fail(f"{name}: row with fewer than 6 fields: {fields}")
            try:
                ts = normalize_timestamp(fields[0])
            except ValueError as exc:
                return fail(f"{name}: {exc}")
            rows.append((ts, fields[1], fields[2], fields[3], fields[4], fields[5]))

    rows.sort(key=lambda row: row[0])
    if len(rows) != EXPECTED_BARS:
        return fail(f"expected {EXPECTED_BARS} bars, merged {len(rows)}")
    if rows[0][0] != FIRST_MS:
        return fail(f"first bar is {iso(rows[0][0])}, expected {iso(FIRST_MS)}")
    if rows[-1][0] != LAST_MS:
        return fail(f"last bar is {iso(rows[-1][0])}, expected {iso(LAST_MS)}")

    gaps = []
    for prev, cur in zip(rows, rows[1:]):
        step = cur[0] - prev[0]
        if step == HOUR_MS:
            continue
        if step == 2 * HOUR_MS:
            gaps.append(prev[0] + HOUR_MS)
            continue
        return fail(
            f"non-hourly step {step} ms between {iso(prev[0])} and {iso(cur[0])}"
        )
    if gaps != [GAP_MS]:
        return fail(f"expected exactly one gap at {iso(GAP_MS)}, found {[iso(g) for g in gaps]}")

    output = Path(args.output)
    with output.open("w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerows(rows)
    print(
        f"build-data: wrote {len(rows)} bars to {output} "
        f"({iso(rows[0][0])} .. {iso(rows[-1][0])}, "
        f"one source gap at {iso(GAP_MS)}); all 36 SHA-256 checksums verified"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
