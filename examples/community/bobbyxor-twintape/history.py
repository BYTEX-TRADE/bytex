"""Prepare research inputs from the FIIT STU public paper replication dataset."""
import csv
import hashlib
import pathlib
import subprocess
import sys
from decimal import Decimal

ROOT = "https://raw.githubusercontent.com/fiit-ba/ML-for-arbitrage-in-cryptoexchanges/777978d4810a38afe4bc457aeece1486e5c93d10/article_dataset/"
HASH = {
    "Binance": "bdfc3c530f565ef7b520ea970d3d25803ef2ea97c195e26979acf5aca5039123",
    "Bybit": "d535abdff2a58a7b5d747466f68c9e7bb652aadaf36b19135fdd66409a2f7a44",
}
START = 1709251200000
END = 1709856000000


def prepare(folder):
    folder.mkdir(exist_ok=True, parents=True)
    for venue, digest in HASH.items():
        path = folder / (venue + ".csv")
        if not path.exists():
            subprocess.run(["curl", "-fsSL", "--retry", "3", ROOT + venue + "_data_BTCUSDT_1m.csv",
                            "-o", str(path)], check=True)
        if hashlib.sha256(path.read_bytes()).hexdigest() != digest:
            raise ValueError(f"Unexpected {venue} snapshot")
        expected = START
        with path.open() as source, (folder / (venue + ".bars")).open("w") as dest:
            for row in csv.DictReader(source):
                start = int(row["dateTime"])
                if not START <= start < END:
                    continue
                o, h, l, c, v = (Decimal(row[k]) for k in ("open", "high", "low", "close", "volume"))
                if start != expected or not 0 < l <= min(o, c) <= max(o, c) <= h or v <= 0:
                    raise ValueError((venue, start))
                expected += 60000
                print(expected // 1000, o, h, l, c, v, file=dest, sep=",")
        if expected != END:
            raise ValueError("Incomplete week")


if __name__ == "__main__":
    prepare(pathlib.Path(sys.argv[1]))
