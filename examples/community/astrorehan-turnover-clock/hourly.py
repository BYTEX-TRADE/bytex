"""Fetch BTC hourly bars separately to check the daily-bar execution assumption."""
import csv
from datetime import datetime, timezone
from hashlib import sha256
import json
from pathlib import Path
from time import sleep
from urllib.request import urlopen

EX = Path(__file__).resolve().parent
out = EX / "obj"
out.mkdir(exist_ok=True)
start, end = [int(datetime.fromisoformat(d).replace(tzinfo=timezone.utc).timestamp()) * 1000
              for d in ("2023-11-30", "2026-12-01")]
part = out / "hours.part"
with part.open("w", newline="") as file:
    writer = csv.writer(file, lineterminator="\n")
    while start < end:
        url = ("https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1h"
               f"&startTime={start}&endTime={end-1}&limit=1000")
        with urlopen(url, timeout=45) as response:
            rows = json.load(response)
        if not rows:
            raise ValueError(start)
        for row in rows:
            if row[0] != start or row[6] != start + 3599999:
                raise ValueError(f"Invalid hourly sequence at {start}")
            writer.writerow(row[:6])
            start += 3600000
        sleep(0.25)
digest = sha256(part.read_bytes()).hexdigest()
print(digest)
if digest != (EX / "hourly.sha256").read_text().strip():
    raise ValueError("Check for revisions before using this file")
part.replace(out / "hours.csv")
