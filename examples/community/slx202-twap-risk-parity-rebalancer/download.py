"""Rebuild the exact replay inputs from public endpoints, without API keys."""
import csv
import hashlib
import io
import json
from pathlib import Path
import sys
import time
from urllib.parse import urlencode
from urllib.request import Request, urlopen


def get(url, **params):
    req = Request(url + "?" + urlencode(params), headers={"User-Agent": "BYTEX-replay/1.0.3"})
    for attempt in range(5):
        try:
            with urlopen(req, timeout=40) as response:
                return json.load(response)
        except (OSError, ValueError):
            if attempt == 4:
                raise
            time.sleep(2 ** attempt)


def save(path, fields, rows, expected):
    buf = io.StringIO(newline="")
    writer = csv.writer(buf, lineterminator="\r\n")
    writer.writerow(fields.split())
    writer.writerows(rows)
    data = buf.getvalue().encode("ascii")
    digest = hashlib.sha256(data).hexdigest()
    print(path.name, len(rows), digest, flush=True)
    if digest != expected:
        raise ValueError(f"Source revision mismatch for {path.name}")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def binance(symbol, endpoint, interval):
    rows = []
    cursor = START
    while cursor < END:
        page = get(endpoint, symbol=symbol, interval=interval, startTime=cursor,
                   endTime=END - 1, limit=1000)
        if not isinstance(page, list) or not page:
            raise ValueError(f"Missing candles at {cursor}")
        for row in page:
            if row[0] != cursor or row[6] != cursor + STEP - 1:
                raise ValueError(f"Unexpected candle at {cursor}")
            cursor += STEP
            rows.append([cursor, *row[1:6]])
    return rows


START, END, STEP = 1704067200000, 1767225600000, 14_400_000
HASHES = {
    "BTCUSDT": "c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0",
    "ETHUSDT": "f07f8062b407b988d1bf75ff5f5faa70e471598193d6834d8b316f38932317a5",
    "SOLUSDT": "da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54",
    "LINKUSDT": "e57822fe3b52f03bcfcec267c0ea9dc95101da4cf5d0f33bf6ab865b55fa03fb",
}


if __name__ == "__main__":
    root = Path(sys.argv[1])
    for symbol, digest in HASHES.items():
        bars = binance(symbol, "https://api.binance.com/api/v3/klines", "4h")
        save(root / f"binance-spot-{symbol}-4h-2024-2025.csv",
             "timestamp open high low close volume", bars, digest)
