"""Downloads the hourly candles this strategy is tested on and writes one CSV and one instrument file per pair.

Source: Binance's public archive, https://data.binance.vision (no account or key). Every archive file is checked
against the SHA-256 Binance publishes beside it. Only the Python standard library is used.

    python prepare_data.py <work-directory>                   download and write the CSV files
    python prepare_data.py <work-directory> <bytex-program>   the same, then fill <work-directory>/catalog

A second run reuses what is already there. `data-manifest.json` lists every file used with its checksum.
"""
import concurrent.futures
import hashlib
import io
import json
import pathlib
import shutil
import subprocess
import sys
import time
import urllib.error
import urllib.request
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
BASE = "https://data.binance.vision/data/spot/monthly/klines/{pair}/1h/{pair}-1h-{month}.zip"
LAST_MONTH = "2026-11"
HOUR_MS = 3_600_000


def months_needed(lists):
    """The listed year, the four months before it for the 100-day average, and the January in which a coin is sold."""
    needed = {}
    for year, coins in lists.items():
        y = int(year)
        months = [f"{y - 1}-{m:02d}" for m in range(9, 13)] + [f"{y}-{m:02d}" for m in range(1, 13)] + [f"{y + 1}-01"]
        for coin in coins:
            needed.setdefault(coin + "BTC", set()).update(m for m in months if m <= LAST_MONTH)
    return needed


def fetch(url):
    for attempt in range(8):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                return response.read()
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return None  # the pair did not trade that month
        except OSError:
            pass
        time.sleep(1 + attempt)
    raise SystemExit(f"Could not download {url}. Run the script again to continue.")


def month_file(job):
    pair, month, cache = job
    target, absent = cache / f"{pair}-{month}.zip", cache / f"{pair}-{month}.absent"
    if absent.exists():
        return pair, month, None
    url = BASE.format(pair=pair, month=month)
    checksum = cache / f"{pair}-{month}.sha256"
    if not (target.exists() and checksum.exists() and hashlib.sha256(target.read_bytes()).hexdigest() == checksum.read_text()):
        body = fetch(url)
        if body is None:
            absent.touch()
            return pair, month, None
        published = fetch(url + ".CHECKSUM").decode().split()[0]
        if hashlib.sha256(body).hexdigest() != published:
            raise SystemExit(f"{url} does not match its published checksum.")
        target.write_bytes(body)
        checksum.write_text(published)
    return pair, month, checksum.read_text()


def rows(path):
    with zipfile.ZipFile(io.BytesIO(path.read_bytes())) as archive:
        for line in archive.read(archive.namelist()[0]).decode().splitlines():
            fields = line.split(",")
            if fields[0].isdigit():
                opened = int(fields[0])
                yield (opened // 1000 if opened > 10**14 else opened), fields[1:6]  # microseconds since 2025


def instrument(pair):
    # One precision for all pairs: 8 decimals in price, which is Binance's step for the small coins, and 3 in size.
    return {
        "kind": "CurrencyPair", "id": f"bx-market:v2/BINANCE/{pair}", "rawSymbol": pair, "assetClass": "crypto",
        "instrumentClass": "spot", "quoteCurrency": "BTC", "baseCurrency": pair[:-3], "settlementCurrency": "BTC",
        "isInverse": False, "pricePrecision": 8, "sizePrecision": 3, "priceIncrement": "0.00000001",
        "sizeIncrement": "0.001", "multiplier": "1", "lotSize": "0.001", "minQuantity": "0.001", "marginInit": 0,
        "marginMaint": 0, "marginSource": "unrecorded", "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0,
        "createdTime": 0,
    }


def fill_catalog(work, program, pairs):
    catalog = work / "catalog"
    if catalog.exists():
        shutil.rmtree(catalog)

    def run(command, *arguments):
        subprocess.run([program, "catalog", command, "--path", str(catalog), *arguments], check=True)

    def candles(pair):
        run("import-csv", "--file", str(work / "csv" / f"{pair}.csv"), "--kind", "bars", "--instrument", f"bx-market:v2/BINANCE/{pair}",
            "--candle-series", f"bx-candle:v2/BINANCE/{pair}/hour/1/last/provider", "--timestamp-format", "unix_ms")

    for pair in pairs:
        run("add-instrument", "--file", str(work / "instruments" / f"{pair}.json"))
    # Every pair is a stream of its own in the catalog, so a few can be written at once.
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        list(pool.map(candles, pairs))


def main(work, program=None):
    if program:
        # On Windows the program has an ending that is easy to leave out.
        found = [path for path in (pathlib.Path(program), pathlib.Path(program + ".exe")) if path.is_file()]
        if not found:
            raise SystemExit(f"There is no program at {program}. Build it first, as the README shows.")
        program = str(found[0].resolve())
    lists = json.loads((HERE / "backtest.json").read_text())["strategies"][0]["payload"]["coins"]
    cache, csv, instruments = work / "archive", work / "csv", work / "instruments"
    for folder in (cache, csv, instruments):
        folder.mkdir(parents=True, exist_ok=True)

    jobs = [(pair, month, cache) for pair, months in sorted(months_needed(lists).items()) for month in sorted(months)]
    with concurrent.futures.ThreadPoolExecutor(12) as pool:
        files = list(pool.map(month_file, jobs))

    manifest = {}
    for pair in sorted({pair for pair, _, _ in files}):
        manifest[pair] = {month: digest for p, month, digest in files if p == pair}
        seen, count = 0, 0
        with (csv / f"{pair}.csv").open("w", newline="\n") as out:
            out.write("timestamp,open,high,low,close,volume\n")
            for month, digest in manifest[pair].items():
                if digest is None:
                    continue
                for opened, values in rows(cache / f"{pair}-{month}.zip"):
                    if opened <= seen:
                        raise SystemExit(f"{pair} {month}: candles out of order")
                    seen, count = opened, count + 1
                    # The Engine stamps a candle with its close.
                    out.write(f"{opened + HOUR_MS},{','.join(values)}\n")
        (instruments / f"{pair}.json").write_text(json.dumps(instrument(pair)))
        missing = [month for month, digest in manifest[pair].items() if digest is None]
        print(f"{pair}: {count} candles" + (f", not traded in {', '.join(missing)}" if missing else ""))
    (work / "data-manifest.json").write_text(json.dumps(manifest, indent=1))
    digest = hashlib.sha256(json.dumps(manifest, sort_keys=True).encode()).hexdigest()
    print(f"{sum(1 for f in files if f[2])} archive files, manifest sha256 {digest}")
    if program:
        fill_catalog(work, program, sorted(manifest))


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        raise SystemExit(__doc__)
    main(pathlib.Path(sys.argv[1]), *sys.argv[2:])
