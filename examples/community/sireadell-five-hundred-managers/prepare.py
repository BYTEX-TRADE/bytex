"""Downloads the daily candles, checks them, and writes the engine's catalog. Run from the repository root, after the build.

Source: monthly spot files of data.binance.vision. Each zip is compared with the SHA-256 Binance publishes beside it, and
each finished table with evidence/data-sha256.txt. Needs Python 3 and nothing else.
"""
import csv, hashlib, io, json, os, subprocess, sys, urllib.request, zipfile
from concurrent.futures import ThreadPoolExecutor

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = "data/five-hundred-managers"
CLI = "src/Bytex.Cli/bin/Release/net10.0/bytex.dll"
BASE = "https://data.binance.vision/data/spot/monthly/klines"
FIRST, LAST = "2020-01", "2026-11"
# Two coins were renamed and swapped one for one by Binance. Their own market first, then the market of the new name.
COINS = {
    "BTC": [("BTCUSDT", "2017-01", "2026-11")],
    "ETH": [("ETHUSDT", "2017-01", "2026-11")],
    "BNB": [("BNBUSDT", "2017-01", "2026-11")],
    "XRP": [("XRPUSDT", "2017-01", "2026-11")],
    "EOS": [("EOSUSDT", "2017-01", "2025-05"), ("AUSDT", "2025-05", "2026-11")],
    "LTC": [("LTCUSDT", "2017-01", "2026-11")],
    "TRX": [("TRXUSDT", "2017-01", "2026-11")],
    "LINK": [("LINKUSDT", "2017-01", "2026-11")],
    "MATIC": [("MATICUSDT", "2019-04", "2024-09"), ("POLUSDT", "2024-09", "2026-11")],
    "VET": [("VETUSDT", "2017-01", "2026-11")],
    "ADA": [("ADAUSDT", "2017-01", "2026-11")],
    "ETC": [("ETCUSDT", "2017-01", "2026-11")],
}


def months(first, last):
    year, month = map(int, first.split("-"))
    while f"{year}-{month:02d}" <= last:
        yield f"{year}-{month:02d}"
        year, month = (year, month + 1) if month < 12 else (year + 1, 1)


def fetch(url, path):
    if not os.path.exists(path):
        for attempt in range(5):
            try:
                data = urllib.request.urlopen(url, timeout=30).read()
                break
            except OSError as error:
                if attempt == 4 or getattr(error, "code", 0) == 404:
                    raise
        with open(path + ".part", "wb") as f:
            f.write(data)
        os.replace(path + ".part", path)
    with open(path, "rb") as f:
        return f.read()


def month_rows(job):
    symbol, month = job
    name = f"{symbol}-1d-{month}.zip"
    url = f"{BASE}/{symbol}/1d/{name}"
    data = fetch(url, f"{OUT}/binance/{name}")
    said = fetch(url + ".CHECKSUM", f"{OUT}/binance/{name}.CHECKSUM").decode().split()[0]
    if hashlib.sha256(data).hexdigest() != said:
        sys.exit(f"{name} does not match Binance's SHA-256")
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        rows = list(csv.reader(io.TextIOWrapper(z.open(z.namelist()[0]))))
    # Binance writes milliseconds up to 2024 and microseconds from 2025. The engine stamps a candle with the moment it ends.
    return [[int(r[0]) // (1000 if len(r[0]) > 13 else 1) + 86_400_000] + r[1:6] for r in rows if r[0].isdigit()]


def table(coin, parts, pool):
    rows = []
    for symbol, first, last in parts:
        new = [r for block in pool.map(month_rows, [(symbol, m) for m in months(max(first, FIRST), last)]) for r in block]
        rows += [r for r in new if not rows or r[0] > rows[-1][0]]
    if any(b[0] <= a[0] for a, b in zip(rows, rows[1:])):
        sys.exit(f"{coin}: candles are not in order")
    text = "timestamp,open,high,low,close,volume\n" + "".join(",".join(map(str, r)) + "\n" for r in rows)
    with open(f"{OUT}/{coin}.csv", "w", newline="\n") as f:
        f.write(text)
    places = lambda columns: max(len(r[c].rstrip("0").partition(".")[2]) for r in rows for c in columns)
    return len(rows), hashlib.sha256(text.encode()).hexdigest(), places((1, 2, 3, 4)), places((5,))


def cli(*arguments):
    done = subprocess.run(["dotnet", CLI, *arguments], capture_output=True, text=True)
    if done.returncode:
        sys.exit(f"{' '.join(arguments)}\n{done.stdout}{done.stderr}")


def main():
    if os.path.isdir(f"{OUT}/catalog"):
        sys.exit(f"{OUT}/catalog is there already. Delete it first: a second import would add every candle again.")
    os.makedirs(f"{OUT}/binance", exist_ok=True)
    sums, jobs = [], []
    with ThreadPoolExecutor(16) as pool:
        for coin, parts in COINS.items():
            count, digest, price, size = table(coin, parts, pool)
            sums.append(f"{digest}  {coin}.csv")
            print(f"{coin:6} {count} days  {digest}")
            key = f"bx-market:v2/BINANCE/{coin}USDT"
            spec = {"kind": "CurrencyPair", "id": key, "rawSymbol": coin + "USDT", "assetClass": "crypto", "instrumentClass": "spot",
                    "quoteCurrency": "USDT", "baseCurrency": coin, "pricePrecision": price, "sizePrecision": size,
                    "priceIncrement": f"{10 ** -price:.{price}f}", "sizeIncrement": f"{10 ** -size:.{size}f}",
                    "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0, "createdTime": 0}
            with open(f"{OUT}/{coin}.json", "w") as f:
                json.dump(spec, f)
            cli("catalog", "add-instrument", "--path", f"{OUT}/catalog", "--file", f"{OUT}/{coin}.json")
            jobs.append(("catalog", "import-csv", "--path", f"{OUT}/catalog", "--file", f"{OUT}/{coin}.csv", "--kind", "bars", "--instrument", key,
                         "--candle-series", f"bx-candle:v2/BINANCE/{coin}USDT/day/1/last/provider", "--timestamp-format", "unix_ms"))
    with ThreadPoolExecutor(4) as pool:
        list(pool.map(lambda job: cli(*job), jobs))
    known = f"{HERE}/evidence/data-sha256.txt"
    if "--write-sums" in sys.argv:
        with open(known, "w", newline="\n") as f:
            f.write("\n".join(sums) + "\n")
    elif open(known).read().split() != " ".join(sums).split():
        sys.exit("The tables differ from evidence/data-sha256.txt")
    print("All files match Binance's SHA-256, all tables match evidence/data-sha256.txt, catalog written")


main()
