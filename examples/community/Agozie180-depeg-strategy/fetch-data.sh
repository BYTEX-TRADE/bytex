#!/usr/bin/env sh
# Download Binance USD1USDT klines (Oct-Nov 2026), verify checksums,
# and build ./catalog from the repository root. Data is NOT redistributed
# in this submission; this script fetches it from Binance's public archive.
set -eu
ENTRY="examples/community/Agozie180-depeg-strategy"
mkdir -p depeg-data depeg-csv
for tf in 1m 15m 1h 1d 1w 1mo; do
  : > "depeg-csv/USD1USDT-$tf.csv"
  for month in 2026-10 2026-11; do
    file="USD1USDT-$tf-$month.zip"
    url="https://data.binance.vision/data/spot/monthly/klines/USD1USDT/$tf/$file"
    curl -sf -o "depeg-data/$file" "$url"
    curl -sf -o "depeg-data/$file.CHECKSUM" "$url.CHECKSUM"
    (cd depeg-data && sha256sum -c "$file.CHECKSUM")
    grep -F "  $file" "$ENTRY/evidence/engine-checksums.txt" | (cd depeg-data && sha256sum -c -)
    unzip -p "depeg-data/$file" >> "depeg-csv/USD1USDT-$tf.csv"
  done
done
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog --file "$ENTRY/usd1usdt-instrument.json"
import() {
  dotnet run --project src/Bytex.Cli -- catalog import-csv \
    --path ./catalog --file "depeg-csv/USD1USDT-$1.csv" --kind bars \
    --instrument bx-market:v2/BINANCE/USD1USDT \
    --candle-series "bx-candle:v2/BINANCE/USD1USDT/$2/last/provider" \
    --timestamp-format unix_us --no-header \
    --columns timestamp=6,open=1,high=2,low=3,close=4,volume=5
}
import 1m minute/1
import 15m minute/15
import 1h hour/1
import 1d day/1
import 1w week/1
import 1mo month/1
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
