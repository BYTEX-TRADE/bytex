"""Download public BTCUSDT spot bars and check the normalized research snapshots."""
import csv
import hashlib
import io
import json
import subprocess
import sys
import zipfile
from decimal import Decimal
from pathlib import Path

START, END = 1709251200000, 1709856000000
PINS = {
    "Binance": "c60b6941ae927a5bff8aa7e6850abb72983e605752c3b18842af626b5485cc7a",
    "Bybit": "e98a21a72272e7259db52c935a619ac88960d279f12f5f395a57daa7550a5c63",
}


def fetch(url):
    return subprocess.check_output(["curl", "--proto", "=https", "--proto-redir", "=https",
                                    "-fsSL", "--max-time", "60", "--retry", "3", url])


def binance():
    for day in range(1, 8):
        name = f"BTCUSDT-1m-2024-03-{day:02d}"
        url = f"https://data.binance.vision/data/spot/daily/klines/BTCUSDT/1m/{name}.zip"
        archive = fetch(url)
        if hashlib.sha256(archive).hexdigest() != fetch(url + ".CHECKSUM").decode().split()[0]:
            raise ValueError(f"Binance archive checksum failed for {name}")
        with zipfile.ZipFile(io.BytesIO(archive)) as z:
            for row in csv.reader(io.StringIO(z.read(name + ".csv").decode())):
                yield row[:6]


def bybit():
    for start in range(START, END, 60000000):
        end = min(END, start + 60000000) - 1
        response = json.loads(fetch("https://api.bybit.com/v5/market/kline?category=spot&symbol=BTCUSDT"
                                    f"&interval=1&start={start}&end={end}&limit=1000"))
        result = response["result"]
        if response["retCode"] or result["symbol"] != "BTCUSDT" or result["category"] != "spot":
            raise ValueError("Wrong Bybit product or query failed")
        for row in reversed(result["list"]):
            yield row[:6]


def normalize(rows):
    expected = START
    lines = []
    for stamp, *prices in rows:
        o, h, l, c, v = map(Decimal, prices)
        if int(stamp) != expected or not 0 < l <= min(o, c) <= max(o, c) <= h or v <= 0:
            raise ValueError(f"Invalid candle or discontinuity at {expected}")
        expected += 60000
        lines.append(",".join([str(expected // 1000), *(format(x.normalize(), "f") for x in (o, h, l, c, v))]))
    if expected != END:
        raise ValueError("Incomplete spot week")
    return ("\n".join(lines) + "\n").encode()


if __name__ == "__main__":
    folder = Path(sys.argv[1])
    folder.mkdir(parents=True, exist_ok=True)
    for venue, source in [("Binance", binance), ("Bybit", bybit)]:
        path = folder / (venue + ".bars")
        data = path.read_bytes() if path.exists() else normalize(source())
        digest = hashlib.sha256(data).hexdigest()
        print(venue, digest, flush=True)
        if digest != PINS[venue]:
            raise ValueError("Source drift, investigate before using this dataset")
        if not path.exists():
            path.write_bytes(data)
