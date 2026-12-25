#!/usr/bin/env python3
"""Build the BTCUSDT 1h and 1d candle CSVs for Floor Absorption from Binance's public archive.

Uses only the Python standard library. Downloads monthly BTCUSDT spot 1h zip files
and their published .CHECKSUM (SHA-256) files from data.binance.vision, verifies
every zip before unpacking, converts timestamps to candle CLOSE time (open + 1h),
aggregates UTC daily candles from the verified hourly rows, and writes the
catalog instrument definition and a SHA-256 manifest of all output CSVs.

Usage (from the repository root):
    python examples/community/jiumeng55-floor-absorption/prepare_data.py --out floor-absorption-data
"""
import argparse
import csv
import hashlib
import io
import json
import os
import time
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal

BASE_URL = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
FIRST_YEAR, FIRST_MONTH = 2021, 1
LAST_YEAR, LAST_MONTH = 2026, 11
HOUR_MS = 3_600_000
DAY_MS = 24 * HOUR_MS

INSTRUMENT = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/BINANCE/BTCUSDT",
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "pricePrecision": 2,
    "sizePrecision": 5,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.00001",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def month_names():
    y, m = FIRST_YEAR, FIRST_MONTH
    while (y, m) <= (LAST_YEAR, LAST_MONTH):
        yield f"BTCUSDT-1h-{y}-{m:02d}.zip"
        if m == 12:
            y, m = y + 1, 1
        else:
            m += 1


def http_get(url, attempts=6):
    last_err = None
    for attempt in range(attempts):
        try:
            with urllib.request.urlopen(url, timeout=60) as resp:
                return resp.read()
        except Exception as exc:  # transient proxy/SSL EOF -> retry with backoff
            last_err = exc
            time.sleep(1.5 * (attempt + 1))
    raise RuntimeError(f"Failed to download {url}: {last_err}")


def fetch_verified(name, cache_dir):
    zip_path = os.path.join(cache_dir, name)
    sum_path = os.path.join(cache_dir, name + ".CHECKSUM")
    if not os.path.exists(sum_path):
        body = http_get(BASE_URL + name + ".CHECKSUM")
        tmp = sum_path + ".part"
        with open(tmp, "wb") as fh:
            fh.write(body)
        os.replace(tmp, sum_path)
    with open(sum_path, "rb") as fh:
        expected = fh.read().decode("ascii").split()[0].strip().lower()

    # Re-download the zip if missing or not matching the checksum
    for _ in range(3):
        if os.path.exists(zip_path):
            with open(zip_path, "rb") as fh:
                body = fh.read()
            if hashlib.sha256(body).hexdigest() == expected:
                return body
        body = http_get(BASE_URL + name)
        tmp = zip_path + ".part"
        with open(tmp, "wb") as fh:
            fh.write(body)
        os.replace(tmp, zip_path)
        if hashlib.sha256(body).hexdigest() == expected:
            return body
    raise RuntimeError(f"SHA-256 checksum mismatch for {name}")


def write_csv(path, rows):
    with open(path, "w", newline="", encoding="ascii") as fh:
        w = csv.writer(fh, lineterminator="\n")
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    with open(path, "rb") as fh:
        digest = hashlib.sha256(fh.read()).hexdigest()
    return digest, len(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", default="floor-absorption-data", help="Output directory")
    args = parser.parse_args()

    cache_dir = os.path.join(args.out, "raw")
    os.makedirs(cache_dir, exist_ok=True)
    names = list(month_names())
    with ThreadPoolExecutor(max_workers=6) as pool:
        blobs = list(pool.map(lambda n: fetch_verified(n, cache_dir), names))
    print(f"Downloaded and SHA-256 verified {len(blobs)} monthly zip archives.")

    hourly = {}
    for name, blob in zip(names, blobs):
        with zipfile.ZipFile(io.BytesIO(blob)) as zf:
            inner = [n for n in zf.namelist() if n.endswith(".csv")][0]
            text = zf.read(inner).decode("ascii")
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue  # skip header row when present
            opened = int(row[0])
            if opened >= 10**14:  # Binance spot archive timestamps in microseconds
                opened //= 1000
            hourly[opened] = (row[1], row[2], row[3], row[4], row[5])

    stamps = sorted(hourly)
    missing_hours = sum((b - a) // HOUR_MS - 1 for a, b in zip(stamps, stamps[1:]) if b - a != HOUR_MS)

    # Close-time convention: a bar stamped T is known at close boundary T (open time T - 1h)
    h_rows = [[t + HOUR_MS, *hourly[t]] for t in stamps]

    by_day = {}
    for t in stamps:
        day_idx = t // DAY_MS
        by_day.setdefault(day_idx, []).append(hourly[t])
    d_rows = []
    for day_idx in sorted(by_day):
        rows = by_day[day_idx]
        # Only emit complete UTC days (24 hourly bars) so the daily EMA baseline is not distorted by partial days
        if len(rows) != 24:
            continue
        high = max((Decimal(r[1]) for r in rows))
        low = min((Decimal(r[2]) for r in rows))
        vol = sum((Decimal(r[4]) for r in rows), Decimal(0))
        d_rows.append([(day_idx + 1) * DAY_MS, rows[0][0], str(high), str(low), rows[-1][3], format(vol, "f")])

    h_path = os.path.join(args.out, "btcusdt-1h.csv")
    d_path = os.path.join(args.out, "btcusdt-1d.csv")
    i_path = os.path.join(args.out, "instrument.json")
    h_sha, h_n = write_csv(h_path, h_rows)
    d_sha, d_n = write_csv(d_path, d_rows)
    with open(i_path, "w", encoding="ascii") as fh:
        json.dump(INSTRUMENT, fh, indent=2)
        fh.write("\n")

    manifest = {
        "source": BASE_URL,
        "months": [names[0], names[-1]],
        "monthCount": len(names),
        "missingHourlySlotsInArchive": missing_hours,
        "files": {
            "btcusdt-1h.csv": {"sha256": h_sha, "rows": h_n},
            "btcusdt-1d.csv": {"sha256": d_sha, "rows": d_n},
        },
    }
    with open(os.path.join(args.out, "manifest.json"), "w", encoding="ascii") as fh:
        json.dump(manifest, fh, indent=2)
        fh.write("\n")

    print(f"{h_sha}  btcusdt-1h.csv  {h_n} rows")
    print(f"{d_sha}  btcusdt-1d.csv  {d_n} rows")
    print(f"Missing hourly slots in archive (informational): {missing_hours}")


if __name__ == "__main__":
    main()