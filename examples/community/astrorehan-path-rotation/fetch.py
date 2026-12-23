"""Download only completed daily bars from the Binance public market data API."""
import csv
from datetime import datetime, timezone
from hashlib import sha256
import json
from pathlib import Path
import sys
import time
from urllib.request import urlopen

DAY = 86_400_000
EX = Path(__file__).resolve().parent
TRANSFER = "--transfer" in sys.argv
OUT = EX / "obj" / "transfer" if TRANSFER else EX / "obj"
OUT.mkdir(parents=True, exist_ok=True)


def stamp(date):
    return int(datetime.fromisoformat(date).replace(tzinfo=timezone.utc).timestamp()) * 1000


assets = "ATOM DOGE ETC TRX XLM ZEC" if TRANSFER else "ETH BNB LTC XRP ADA LINK"
manifest = EX / ("transfer.txt" if TRANSFER else "sha256.txt")
for asset in assets.split():
    symbol = asset + "USDT"
    start, end = stamp("2020-01-01"), stamp("2026-12-01")
    rows = []
    while start < end:
        url = (f"https://data-api.binance.vision/api/v3/klines?symbol={symbol}&interval=1d"
               f"&startTime={start}&endTime={end-1}&limit=1000")
        with urlopen(url, timeout=30) as response:
            batch = json.load(response)
        if not batch:
            raise ValueError(f"Missing history at {start}")
        for row in batch:
            if row[0] != start or row[6] != start + DAY - 1:
                raise ValueError(f"Off-grid bar at {start}")
            date = datetime.fromtimestamp(start // 1000, timezone.utc).date()
            rows.append([date, *row[1:6]])
            start += DAY
        time.sleep(0.2)
    temp = OUT / (symbol + ".part")
    with temp.open("w", newline="") as file:
        csv.writer(file, lineterminator="\n").writerows(rows)
    record = f"{symbol} {len(rows)} {sha256(temp.read_bytes()).hexdigest()}"
    if record not in manifest.read_text().splitlines():
        raise ValueError(f"Data revision detected. Inspect {temp} before proceeding.")
    temp.replace(OUT / (symbol + ".csv"))
    print(record)
