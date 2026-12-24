#!/usr/bin/env bash
# Downloads the public Binance spot 4-hour candles for BTCUSDT, checks every file against the checksum Binance
# publishes beside it, and imports the result into a local catalog. Run it from the repository root.
# Needs bash, curl, unzip, awk, sha256sum (or shasum) and the .NET SDK. No account or key is involved.
set -euo pipefail
export LC_ALL=C
command -v sha256sum > /dev/null || sha256sum() { shasum -a 256 "$@"; }

symbol=BTCUSDT
last=2026-11
expected=ca08b98a69b4605a77e1c5d9b3d1d28dfc412ee6908880db3108b1dd85ff78d1
work=data/apexweb-adam-regime-keltner
source=https://data.binance.vision/data/spot/monthly/klines/$symbol/4h

if [[ -e "$work/catalog" ]]; then
  echo "$work/catalog already exists. Move it away to prepare the data again." >&2
  exit 1
fi

mkdir -p "$work/zip"

months=()
for year in {2020..2026}; do
  for month in 01 02 03 04 05 06 07 08 09 10 11 12; do
    [[ "$year-$month" > "$last" ]] || months+=("$year-$month")
  done
done

for month in "${months[@]}"; do
  file=$symbol-4h-$month.zip
  printf 'url = "%s"\noutput = "%s"\n' "$source/$file" "$work/zip/$file"
  printf 'url = "%s"\noutput = "%s"\n' "$source/$file.CHECKSUM" "$work/zip/$file.CHECKSUM"
done | curl --fail --silent --show-error --retry 3 --parallel --parallel-max 8 --config -

(cd "$work/zip" && sha256sum --check --quiet ./*.CHECKSUM)

# Column 1 is the open time: milliseconds until the end of 2024, microseconds after. The engine stamps a bar with
# its close, so the time is the first 13 digits plus four hours.
{
  echo timestamp,open,high,low,close,volume
  for month in "${months[@]}"; do
    unzip -p "$work/zip/$symbol-4h-$month.zip"
  done | awk -F, 'BEGIN { OFS = "," } $1 ~ /^[0-9]+$/ { printf "%.0f", substr($1, 1, 13) + 14400000; print "", $2, $3, $4, $5, $6 }'
} > "$work/bars.csv"

echo "$expected  $work/bars.csv" | sha256sum --check

cat > "$work/instrument.json" <<'JSON'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "settlementCurrency": "USDT",
  "isInverse": false,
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
JSON

cli() { dotnet run --project src/Bytex.Cli -c Release -- "$@"; }
cli catalog add-instrument --path "$work/catalog" --file "$work/instrument.json"
cli catalog import-csv --path "$work/catalog" --file "$work/bars.csv" --kind bars \
  --instrument "bx-market:v2/BINANCE/$symbol" \
  --candle-series "bx-candle:v2/BINANCE/$symbol/hour/4/last/provider" --timestamp-format unix_ms
