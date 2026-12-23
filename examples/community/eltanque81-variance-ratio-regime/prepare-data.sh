#!/usr/bin/env bash
# Builds the backtest catalog from Binance's public monthly kline archive (spot BTCUSDT, 4h).
# Run from the repository root:
#   bash examples/community/eltanque81-variance-ratio-regime/prepare-data.sh
# Needs curl, unzip, awk and sha256sum (Linux) or shasum (macOS). Writes ./data-vr and ./catalog-vr.
set -euo pipefail

RAW="./data-vr"
CATALOG="./catalog-vr"
CLI=(dotnet run --project src/Bytex.Cli -c Release --)
BASE="https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h"

if command -v sha256sum >/dev/null; then SHA=(sha256sum -c); else SHA=(shasum -a 256 -c); fi

mkdir -p "$RAW"
for year in 2022 2023 2024 2025; do
  for month in 01 02 03 04 05 06 07 08 09 10 11 12; do
    file="BTCUSDT-4h-$year-$month.zip"
    [ -f "$RAW/$file" ] || curl -sfL -o "$RAW/$file" "$BASE/$file"
    [ -f "$RAW/$file.CHECKSUM" ] || curl -sfL -o "$RAW/$file.CHECKSUM" "$BASE/$file.CHECKSUM"
    (cd "$RAW" && "${SHA[@]}" "$file.CHECKSUM" >/dev/null)
    unzip -qo "$RAW/$file" -d "$RAW"
  done
done

# Binance stamps a kline with its open time, in milliseconds up to 2024 and microseconds from
# 2025. The engine stamps a bar with its close, so the import uses open time + 4 hours, in ms.
cat "$RAW"/BTCUSDT-4h-20*.csv \
  | awk -F, '{ t = $1; if (t > 100000000000000) t = int(t / 1000); printf "%.0f,%s,%s,%s,%s,%s\n", t + 14400000, $2, $3, $4, $5, $6 }' \
  | sort -t, -k1,1n -u > "$RAW/btcusdt-4h.csv"

echo "rows: $(wc -l < "$RAW/btcusdt-4h.csv")"
if command -v sha256sum >/dev/null; then sha256sum "$RAW/btcusdt-4h.csv"; else shasum -a 256 "$RAW/btcusdt-4h.csv"; fi

# Binance spot BTCUSDT: 0.01 USDT tick, 0.00001 BTC step, 0.1% maker and taker fee.
cat > "$RAW/btcusdt-binance.json" <<'JSON'
{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","multiplier":"1","lotSize":"0.00001","minQuantity":"0.00001","marginInit":0,"marginMaint":0,"marginSource":"unrecorded","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}
JSON

rm -rf "$CATALOG"
"${CLI[@]}" catalog add-instrument --path "$CATALOG" --file "$RAW/btcusdt-binance.json"
"${CLI[@]}" catalog import-csv --path "$CATALOG" --file "$RAW/btcusdt-4h.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
"${CLI[@]}" catalog info --path "$CATALOG"
