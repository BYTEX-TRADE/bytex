"""Downloads the hourly candles and funding rates this strategy is tested on and fills an Engine catalog with them.

Source: Binance's public archive, https://data.binance.vision (no account or key). Every archive file is checked
against the SHA-256 Binance publishes beside it. Only the Python standard library is used.

    python prepare_data.py <work-directory> <bytex-program> <LiquidationGuard-program>

A second run reuses the downloads. `data-manifest.json` lists every file used with its checksum.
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

BASE = "https://data.binance.vision/data/futures/um/monthly/"
KINDS = {"candles": "klines/{pair}/1h/{pair}-1h-{month}.zip", "funding": "fundingRate/{pair}/{pair}-fundingRate-{month}.zip"}
FIRST = {"BTCUSDT": "2020-01", "ETHUSDT": "2020-01", "SOLUSDT": "2020-10"}
LAST_MONTH = "2026-11"
PRICE_DECIMALS = {"BTCUSDT": 2, "ETHUSDT": 2, "SOLUSDT": 4}
HOUR_MS = 3_600_000


def fetch(url):
    for attempt in range(8):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                return response.read()
        except urllib.error.HTTPError as error:
            if error.code == 404:
                raise SystemExit(f"{url} does not exist.") from error
        except OSError:
            pass
        time.sleep(1 + attempt)
    raise SystemExit(f"Could not download {url}. Run the script again to continue.")


def archive_file(job):
    pair, kind, month, cache = job
    target, checksum = cache / f"{pair}-{kind}-{month}.zip", cache / f"{pair}-{kind}-{month}.sha256"
    if not (target.exists() and checksum.exists() and hashlib.sha256(target.read_bytes()).hexdigest() == checksum.read_text()):
        url = BASE + KINDS[kind].format(pair=pair, month=month)
        body, published = fetch(url), fetch(url + ".CHECKSUM").decode().split()[0]
        if hashlib.sha256(body).hexdigest() != published:
            raise SystemExit(f"{url} does not match its published checksum.")
        target.write_bytes(body)
        checksum.write_text(published)
    return pair, kind, month, checksum.read_text()


def rows(path):
    with zipfile.ZipFile(io.BytesIO(path.read_bytes())) as archive:
        for line in archive.read(archive.namelist()[0]).decode().splitlines():
            fields = line.split(",")
            if fields[0].isdigit():
                yield int(fields[0]), fields[1:]


def instrument(pair):
    decimals = PRICE_DECIMALS[pair]
    return {
        "kind": "CryptoPerpetual", "id": f"bx-market:v2/BINANCE/{pair}", "rawSymbol": pair, "assetClass": "crypto",
        "instrumentClass": "swap", "quoteCurrency": "USDT", "baseCurrency": pair[:-4], "settlementCurrency": "USDT",
        "isInverse": False, "pricePrecision": decimals, "sizePrecision": 3, "priceIncrement": f"{10 ** -decimals:.{decimals}f}",
        "sizeIncrement": "0.001", "multiplier": "1", "lotSize": "0.001", "minQuantity": "0.001", "marginInit": 0.01,
        "marginMaint": 0.01, "marginSource": "unrecorded", "makerFee": 0.0005, "takerFee": 0.0005, "eventTime": 0,
        "createdTime": 0,
    }


def program_at(name):
    # On Windows the program has an ending that is easy to leave out.
    found = [path for path in (pathlib.Path(name), pathlib.Path(name + ".exe")) if path.is_file()]
    if not found:
        raise SystemExit(f"There is no program at {name}. Build it first, as the README shows.")
    return str(found[0].resolve())


def main(work, bytex, funding_program):
    bytex, funding_program = program_at(bytex), program_at(funding_program)
    cache, catalog = work / "archive", work / "catalog"
    cache.mkdir(parents=True, exist_ok=True)
    months = [f"{y}-{m:02d}" for y in range(2020, 2027) for m in range(1, 13)]
    jobs = [(pair, kind, month, cache) for pair in FIRST for kind in KINDS for month in months if FIRST[pair] <= month <= LAST_MONTH]
    with concurrent.futures.ThreadPoolExecutor(12) as pool:
        files = list(pool.map(archive_file, jobs))
    manifest = {f"{pair} {kind} {month}": digest for pair, kind, month, digest in files}
    (work / "data-manifest.json").write_text(json.dumps(manifest, indent=1))

    if catalog.exists():
        shutil.rmtree(catalog)
    for kind in ("candles", "funding", "instruments"):
        (work / kind).mkdir(exist_ok=True)
    for pair in FIRST:
        candles, funding, seen = work / "candles" / f"{pair}.csv", work / "funding" / f"{pair}.csv", 0
        with candles.open("w", newline="\n") as out:
            out.write("timestamp,open,high,low,close,volume\n")
            for month in (m for p, k, m, _ in files if (p, k) == (pair, "candles")):
                for opened, values in rows(cache / f"{pair}-candles-{month}.zip"):
                    if seen and opened != seen + HOUR_MS:
                        print(f"{pair}: {(opened - seen) // HOUR_MS - 1} candles missing before {time.strftime('%Y-%m-%d %H:%M', time.gmtime(opened / 1000))}")
                    if opened <= seen:
                        raise SystemExit(f"{pair} {month}: candles out of order")
                    seen = opened
                    out.write(f"{opened + HOUR_MS},{','.join(values[:5])}\n")  # the Engine stamps a candle with its close
        with funding.open("w", newline="\n") as out:
            for month in (m for p, k, m, _ in files if (p, k) == (pair, "funding")):
                for charged, values in rows(cache / f"{pair}-funding-{month}.zip"):
                    out.write(f"{charged},{values[1]}\n")
        definition = work / "instruments" / f"{pair}.json"
        definition.write_text(json.dumps(instrument(pair)))
        key = f"BINANCE/{pair}"
        subprocess.run([bytex, "catalog", "add-instrument", "--path", str(catalog), "--file", str(definition)], check=True)
        subprocess.run([bytex, "catalog", "import-csv", "--path", str(catalog), "--file", str(candles), "--kind", "bars",
                        "--instrument", f"bx-market:v2/{key}", "--candle-series", f"bx-candle:v2/{key}/hour/1/last/provider",
                        "--timestamp-format", "unix_ms"], check=True)
    subprocess.run([funding_program, str(catalog), *(str(work / "funding" / f"{pair}.csv") for pair in FIRST)], check=True)
    digest = hashlib.sha256(json.dumps(manifest, sort_keys=True).encode()).hexdigest()
    print(f"{len(files)} archive files, manifest sha256 {digest}")


if __name__ == "__main__":
    if len(sys.argv) != 4:
        raise SystemExit(__doc__)
    main(pathlib.Path(sys.argv[1]), *sys.argv[2:])
