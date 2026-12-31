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


START, END, STEP = 1735689600000, 1767225600000, 3600000
SPOT = "https://api.binance.com/api/v3/klines"
FUTURES = "https://fapi.binance.com/fapi/v1/"


def funding():
    cursor = START
    rows = []
    while cursor < END:
        page = get(FUTURES + "fundingRate", symbol="ETHUSDT",
                   startTime=cursor, endTime=END - 1, limit=1000)
        if not page:
            break
        for row in page:
            ts = int(row["fundingTime"])
            scheduled = START + len(rows) * 8 * STEP
            if row["symbol"] != "ETHUSDT" or not scheduled <= ts < scheduled + 60_000:
                raise ValueError(f"Unexpected settlement at {ts}")
            rows.append([ts, row["fundingRate"]])
            cursor = ts + 1
        if len(page) < 1000:
            break
    if len(rows) != 1095:
        raise ValueError("Expected three eight-hour settlements per day")
    return rows


if __name__ == "__main__":
    root = Path(sys.argv[1])
    save(root / "binance-usdm-ETHUSDT-funding-2025.csv", "timestamp rate", funding(),
         "52af7af2b4ef0d7cbadbbc237517a8f735c340a86d97b8adb1d52ff235aec514")
    fields = "timestamp open high low close volume"
    save(root / "binance-spot-ETHUSDT-1h-2025.csv", fields, binance("ETHUSDT", SPOT, "1h"),
         "7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d")
    save(root / "binance-usdm-ETHUSDT-1h-2025.csv", fields, binance("ETHUSDT", FUTURES + "klines", "1h"),
         "c0085235ef12d28d8e4b93618c0666ea4e0b93f9e8ed320465a4e02dc467a782")
