#!/usr/bin/env python3
"""Fetch Binance spot ETHUSDT 4h candles (2021-01 .. 2026-11) from data.binance.vision.

Usage: python3 fetch_data.py <output-dir>

Standard library only. Each monthly archive is verified against the SHA-256
Binance publishes next to it. Candles are stamped with their close time.
The finished CSV is compared with the checksum the submitted result used.
"""
import hashlib
import json
import io
import pathlib
import sys
import time
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor

SYMBOL = "ETHUSDT"
ROOT = f"https://data.binance.vision/data/spot/monthly/klines/{SYMBOL}/4h"
BAR_MS = 4 * 3600 * 1000
MONTHS = [f"{y}-{m:02d}" for y in range(2021, 2027) for m in range(1, 13) if (y, m) <= (2026, 11)]
EXPECTED_CSV_SHA256 = "2333d33874684f800143f9c0fe4bb17aef41ed08bcf800ba07ca3c7992842ae7"


# Fixed instrument definition used by the submitted backtest.
# Written to the output directory because the repository's example tests read every
# .json file under examples/ as an Engine document.
INSTRUMENT = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/BINANCE/ETHUSDT",
    "rawSymbol": "ETHUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "baseCurrency": "ETH",
    "quoteCurrency": "USDT",
    "pricePrecision": 2,
    "priceIncrement": "0.01",
    "sizePrecision": 4,
    "sizeIncrement": "0.0001",
    "minQuantity": "0.0001",
    "makerFee": 0.001,
    "takerFee": 0.001,
}


def get(url):
    for attempt in range(5):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-fetch"})
            with urllib.request.urlopen(req, timeout=60) as resp:
                return resp.read()
        except OSError:
            if attempt == 4:
                raise
            time.sleep(2 * (attempt + 1))


def month(m):
    name = f"{SYMBOL}-4h-{m}.zip"
    blob = get(f"{ROOT}/{name}")
    digest = hashlib.sha256(blob).hexdigest()
    if digest != get(f"{ROOT}/{name}.CHECKSUM").decode().split()[0]:
        raise SystemExit(f"checksum mismatch: {name}")
    rows = []
    with zipfile.ZipFile(io.BytesIO(blob)) as zf:
        for line in zf.read(zf.namelist()[0]).decode().splitlines():
            cols = line.split(",")
            if not cols[0].isdigit():
                continue
            opened = int(cols[0])
            if opened > 10**14:  # microseconds from 2025 onward
                opened //= 1000
            rows.append((opened + BAR_MS, cols[1:6]))
    return f"{digest}  {name}", rows


def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    out = pathlib.Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(8) as pool:
        results = list(pool.map(month, MONTHS))
    rows = sorted(r for _, rs in results for r in rs)
    if len({t for t, _ in rows}) != len(rows):
        raise SystemExit("duplicate candles")
    csv = "timestamp,open,high,low,close,volume\n" + "".join(
        ",".join([str(t), *v]) + "\n" for t, v in rows)
    data = csv.encode()
    (out / f"{SYMBOL}-4h.csv").write_bytes(data)
    (out / "instrument.json").write_text(json.dumps(INSTRUMENT, indent=2) + '\n', encoding="utf-8")
    (out / "archive-checksums.txt").write_text("\n".join(c for c, _ in results) + "\n")
    digest = hashlib.sha256(data).hexdigest()
    print(f"{len(rows)} candles, sha256 {digest}")
    if digest != EXPECTED_CSV_SHA256:
        raise SystemExit(f"CSV differs from the submitted dataset ({EXPECTED_CSV_SHA256})")


if __name__ == "__main__":
    main()
