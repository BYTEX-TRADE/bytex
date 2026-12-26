"""Downloads Binance spot BTCUSDT 1h candles, checks them against SHA256SUMS and writes one CSV.

Also writes the instrument definition. Everything goes to data/shadow-first at the repository root.

Run from the repository root. Uses only the Python standard library.
"""
import hashlib
import io
import pathlib
import urllib.request
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
DATA = HERE.parents[2] / "data" / "shadow-first"
RAW = DATA / "raw"
CSV = DATA / "btcusdt-1h.csv"
BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
HOUR_MS = 3_600_000

# Written by hand, not read from the exchange: tick size, lot size, minimum notional and a 0.1% fee.
INSTRUMENT = """\
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "settlementCurrency": "USDT",
  "pricePrecision": 2,
  "sizePrecision": 5,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.00001",
  "multiplier": "1",
  "lotSize": "0.00001",
  "minQuantity": "0.00001",
  "minNotional": "5 USDT",
  "makerFee": 0.001,
  "takerFee": 0.001
}
"""

RAW.mkdir(parents=True, exist_ok=True)
rows = ["timestamp,open,high,low,close,volume"]
for line in (HERE / "SHA256SUMS").read_text().splitlines():
    expected, name = line.split()
    path = RAW / name
    if not path.exists():
        with urllib.request.urlopen(BASE + name, timeout=60) as response:
            path.write_bytes(response.read())
    blob = path.read_bytes()
    actual = hashlib.sha256(blob).hexdigest()
    if actual != expected:
        raise SystemExit(f"checksum mismatch for {name}: {actual}")
    with zipfile.ZipFile(io.BytesIO(blob)) as archive:
        for kline in archive.read(archive.namelist()[0]).decode().splitlines():
            if not kline[0].isdigit():
                continue
            fields = kline.split(",")
            open_time = int(fields[0])
            # Binance switched these files from milliseconds to microseconds in 2025.
            open_time = open_time // 1000 if open_time > 10**14 else open_time
            # The engine stamps a bar with its close time.
            rows.append(",".join([str(open_time + HOUR_MS), *fields[1:6]]))

CSV.write_text("\n".join(rows) + "\n")
(DATA / "btcusdt.json").write_text(INSTRUMENT)
print(f"{len(rows) - 1} bars written to {CSV}")
