"""Download Binance spot 4-hour candles as the CSV the strategy's README imports. Standard library only.

    python3 fetch-data.py ETHUSDT ethusdt-4h.csv

Covers opens from 2018-01-01 to 2026-11-30 20:00 UTC. Each row is stamped with the candle's CLOSE time, because a
bar is only known then, and the engine replays a bar at its timestamp.
"""
import hashlib
import json
import sys
import urllib.request

START, END, STEP = 1514764800000, 1796083200000, 4 * 3600 * 1000


def main(symbol: str, path: str) -> None:
    rows = {}
    for start in range(START, END, 1000 * STEP):
        last = min(start + 1000 * STEP, END) - 1
        url = (
            "https://data-api.binance.vision/api/v3/klines"
            f"?symbol={symbol}&interval=4h&limit=1000&startTime={start}&endTime={last}"
        )
        with urllib.request.urlopen(url, timeout=30) as response:
            for candle in json.load(response):
                rows[candle[0]] = candle[1:6]

    text = "timestamp,open,high,low,close,volume\n" + "".join(
        ",".join([str(opened + STEP), *rows[opened]]) + "\n" for opened in sorted(rows)
    )
    data = text.encode()
    with open(path, "wb") as file:
        file.write(data)
    print(len(rows), "candles, sha256", hashlib.sha256(data).hexdigest())


if __name__ == "__main__":
    main(*sys.argv[1:])
