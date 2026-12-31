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


def bybit():
    rows = []
    for start in range(START, END, 1000 * STEP):
        data = get("https://api.bybit.com/v5/market/kline", category="spot", symbol="BTCUSDT",
                   interval=240, start=start, end=min(start + 1000 * STEP, END) - 1, limit=1000)
        if data["retCode"] != 0 or data["result"]["category"] != "spot":
            raise ValueError(data["retMsg"])
        for row in reversed(data["result"]["list"]):
            rows.append([int(row[0]) + STEP, *row[1:6]])
    return rows


def okx():
    rows = []
    end = END
    while end > START:
        data = get("https://www.okx.com/api/v5/market/history-candles",
                   instId="BTC-USDT", bar="4H", after=end, limit=100)
        if data["code"] != "0" or not data["data"]:
            raise ValueError(f"Missing page before {end}")
        for row in data["data"]:
            ts = int(row[0])
            if ts != end - STEP or row[8] != "1":
                raise ValueError(f"Missing or unconfirmed OKX bar at {ts}")
            if ts >= START:
                rows.append([ts + STEP, *row[1:6]])
            end = ts
        time.sleep(0.15)
    return list(reversed(rows))


if __name__ == "__main__":
    root = Path(sys.argv[1])
    for name, download, digest in [
        ("bybit-spot-BTCUSDT", bybit, "e35442ac089526e321c3da9cfa83f0903844b59678a46c336014de8422e6e66b"),
        ("binance-spot-BTCUSDT", lambda: binance("BTCUSDT", "https://api.binance.com/api/v3/klines", "4h"),
         "c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0"),
        ("okx-spot-BTC-USDT", okx, "9f9330efa3ddf13ae6ac0a96e6de9de8f4d82e38ae81b4dea25e22368a6aafe6")
    ]:
        rows = download()
        if [r[0] for r in rows] != list(range(START + STEP, END + 1, STEP)):
            raise ValueError(f"{name} has gaps, duplicates or out-of-order bars")
        save(root / f"{name}-4h-2024-2025.csv", "timestamp open high low close volume", rows, digest)
