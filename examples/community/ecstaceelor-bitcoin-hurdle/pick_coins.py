"""Rebuilds the yearly coin lists from Binance's public archive and compares them with those in backtest.json.

    python pick_coins.py <work-directory>

For every 1 January it takes all coin/BTC pairs in the archive, delisted ones included, ranks them by the BTC traded in the
December before, and keeps the first ten that RULES.md allows. Only the Python standard library is used. It reads several
thousand small files; a second run reuses them.
"""
import concurrent.futures
import io
import json
import pathlib
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
LISTING = "https://s3-ap-northeast-1.amazonaws.com/data.binance.vision?delimiter=/&prefix=data/spot/monthly/klines/"
CANDLES = "https://data.binance.vision/data/spot/monthly/klines/{pair}/1d/{pair}-1d-{month}.zip"
YEARS = range(2019, 2027)

# Made to follow a dollar, bitcoin, gold or a staked coin.
FOLLOWERS = {"TUSD", "USDC", "PAX", "USDS", "BUSD", "DAI", "WBTC", "BTCB", "PAXG", "XAUT", "WBETH", "BETH", "BNSOL"}


def fetch(url):
    for attempt in range(8):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                return response.read()
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return None
        except OSError:
            pass
        time.sleep(1 + attempt)
    raise SystemExit(f"Could not download {url}. Run the script again to continue.")


def btc_pairs():
    pairs, marker = [], ""
    while True:
        page = fetch(LISTING + ("&marker=" + urllib.parse.quote(marker) if marker else "")).decode()
        found = re.findall(r"<Prefix>data/spot/monthly/klines/([^/<]+)/</Prefix>", page)
        pairs += found
        if "<IsTruncated>true" not in page:
            return sorted(p for p in set(pairs) if p.endswith("BTC") and p != "BTC")
        marker = f"data/spot/monthly/klines/{found[-1]}/"


def main(work):
    cache = work / "daily"
    cache.mkdir(parents=True, exist_ok=True)

    def month(pair, name):
        """BTC traded in the month and the number of daily candles."""
        saved = cache / f"{pair}-{name}.json"
        if not saved.exists():
            body, rows = fetch(CANDLES.format(pair=pair, month=name)), []
            if body:
                with zipfile.ZipFile(io.BytesIO(body)) as archive:
                    rows = [r.split(",") for r in archive.read(archive.namelist()[0]).decode().split() if r[0].isdigit()]
            saved.write_text(json.dumps([sum(float(r[7]) for r in rows), len(rows)]))
        return json.loads(saved.read_text())

    pairs, lists = btc_pairs(), {}
    print(f"{len(pairs)} coin/BTC pairs in the archive")
    with concurrent.futures.ThreadPoolExecutor(24) as pool:
        for year in YEARS:
            december = dict(zip(pairs, pool.map(lambda p: month(p, f"{year - 1}-12"), pairs)))
            ranked = sorted((p for p in pairs if december[p][1]), key=lambda p: -december[p][0])
            chosen = lists[str(year)] = []
            for pair in ranked:
                if len(chosen) == 10:
                    break
                days = december[pair][1] + sum(month(pair, f"{year - 1}-{m:02d}")[1] for m in (9, 10, 11))
                if pair[:-3] not in FOLLOWERS and days >= 100:
                    chosen.append(pair[:-3])
            print(year, " ".join(chosen))
    if lists != json.loads((HERE / "backtest.json").read_text())["strategies"][0]["payload"]["coins"]:
        raise SystemExit("These lists differ from those in backtest.json.")
    print("The lists match those in backtest.json.")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    main(pathlib.Path(sys.argv[1]))
