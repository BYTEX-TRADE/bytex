#!/usr/bin/env bash
# Builds the backtest catalog from Binance's public monthly kline archive (spot BTCUSDT, 4h).
# Run from the repository root:
#   bash examples/community/piolpro-kama-volatility-regime/prepare-data.sh
# Needs curl, unzip, python3 and sha256sum (Linux) or shasum (macOS).
# Writes ./kama-regime-data and ./kama-regime-catalog.
set -euo pipefail

RAW="./kama-regime-data/raw"
OUT="./kama-regime-data"
CATALOG="./kama-regime-catalog"
CLI=(dotnet run --project src/Bytex.Cli -c Release --)
BASE="https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h"

if command -v sha256sum >/dev/null; then SHA=(sha256sum -c); else SHA=(shasum -a 256 -c); fi

mkdir -p "$RAW"
for year in 2021 2022 2023 2024 2025 2026; do
  for month in 01 02 03 04 05 06 07 08 09 10 11 12; do
    file="BTCUSDT-4h-$year-$month.zip"
    [ -f "$RAW/$file" ] || curl -sfL -o "$RAW/$file" "$BASE/$file" || { rm -f "$RAW/$file"; continue; }
    [ -f "$RAW/$file.CHECKSUM" ] || curl -sfL -o "$RAW/$file.CHECKSUM" "$BASE/$file.CHECKSUM"
    (cd "$RAW" && "${SHA[@]}" "$file.CHECKSUM" >/dev/null)
    unzip -qo "$RAW/$file" -d "$RAW"
  done
done

# Binance stamps a kline with its open time (milliseconds up to 2024, microseconds from 2025).
# The engine stamps a bar with its close, so each row is stamped open time + 4 hours.
python3 - "$RAW" "$OUT/btcusdt-4h.csv" <<'PY'
import csv, glob, hashlib, sys
raw, out = sys.argv[1], sys.argv[2]
rows = {}
for fn in sorted(glob.glob(f"{raw}/BTCUSDT-4h-*.csv")):
    for r in csv.reader(open(fn)):
        if not r or not r[0].isdigit():
            continue
        t = int(r[0])
        if t > 10**14:
            t //= 1000
        rows[t] = r[1:6]
keys = sorted(rows)
step = 4 * 3600 * 1000
gaps = sum((b - a) // step - 1 for a, b in zip(keys, keys[1:]) if b - a != step)
with open(out, "w", newline="") as f:
    for t in keys:
        f.write(f"{t + step}," + ",".join(rows[t]) + "\n")
print(f"rows: {len(keys)}  missing bars: {gaps}")
print(hashlib.sha256(open(out, "rb").read()).hexdigest(), "btcusdt-4h.csv")
PY

# Binance spot BTCUSDT: 0.01 USDT tick, 0.00001 BTC step, 0.1% maker and taker fee.
cat > "$OUT/btcusdt-binance.json" <<'JSON'
{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","multiplier":"1","lotSize":"0.00001","minQuantity":"0.00001","marginInit":0,"marginMaint":0,"marginSource":"unrecorded","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}
JSON

rm -rf "$CATALOG"
"${CLI[@]}" catalog add-instrument --path "$CATALOG" --file "$OUT/btcusdt-binance.json"
"${CLI[@]}" catalog import-csv --path "$CATALOG" --file "$OUT/btcusdt-4h.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
"${CLI[@]}" catalog info --path "$CATALOG"
