#!/usr/bin/env bash
# Downloads Binance public BTCUSDT 1-hour spot klines from data.binance.vision,
# verifies every archive against the SHA-256 Binance publishes beside it,
# restamps each bar on its close time (the engine bar convention), and imports
# the bars into a local catalog. Run from the repository root.
# Needs: bash, curl, unzip, sha256sum, python3, dotnet.
#
# Usage: fetch-data.sh [year ...]
# With no arguments it fetches 2023 and 2024 into ./catalog-btcusdt-1h, which
# is the window backtest.json runs. Naming other years fetches those years
# instead, into ./catalog-btcusdt-1h-<first>-<last> (or -<year> for one year),
# which is how the out-of-sample windows in the README are built.
set -euo pipefail

SYMBOL=BTCUSDT
INTERVAL=1h
BASE=https://data.binance.vision/data/spot/monthly/klines/$SYMBOL/$INTERVAL

if [ "$#" -eq 0 ]; then
  YEARS="2023 2024"
  SUFFIX=""
else
  YEARS="$*"
  first=$(echo "$YEARS" | cut -d' ' -f1)
  last=$(echo "$YEARS" | rev | cut -d' ' -f1 | rev)
  if [ "$first" = "$last" ]; then SUFFIX="-$first"; else SUFFIX="-$first-$last"; fi
fi
WORK=./.btcusdt-1h-data$SUFFIX
CATALOG=./catalog-btcusdt-1h$SUFFIX

mkdir -p "$WORK"
for y in $YEARS; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    f="$SYMBOL-$INTERVAL-$y-$m.zip"
    [ -f "$WORK/$f" ] || curl -fsSL "$BASE/$f" -o "$WORK/$f"
    [ -f "$WORK/$f.CHECKSUM" ] || curl -fsSL "$BASE/$f.CHECKSUM" -o "$WORK/$f.CHECKSUM"
    (cd "$WORK" && sha256sum -c "$f.CHECKSUM" >/dev/null)
    unzip -o -q "$WORK/$f" -d "$WORK"
  done
done

# Binance rows: open_time,open,high,low,close,volume,close_time,...
# The engine stamps a time bar on its close, so the timestamp is open + 1h.
# Older archives stamp open_time in milliseconds and newer ones in
# microseconds, so anything past the millisecond range is scaled down first.
python3 - "$WORK" "$SYMBOL" "$INTERVAL" <<'PYEOF'
import csv, glob, json, os, sys
work, symbol, interval = sys.argv[1:4]
rows = []
for path in sorted(glob.glob(os.path.join(work, symbol + "-" + interval + "-*.csv"))):
    with open(path, newline="") as fh:
        for r in csv.reader(fh):
            if not r or not r[0].isdigit():
                continue
            open_ms = int(r[0])
            if open_ms > 100000000000000:
                open_ms //= 1000
            rows.append((open_ms + 3600000, r[1], r[2], r[3], r[4], r[5]))
rows.sort()
with open(os.path.join(work, "bars.csv"), "w", newline="") as out:
    w = csv.writer(out, lineterminator="\n")
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)
instrument = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/BINANCE/BTCUSDT",
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "pricePrecision": 2,
    "sizePrecision": 5,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.00001",
    "minQuantity": "0.00001",
    "makerFee": 0.001,
    "takerFee": 0.001,
}
with open(os.path.join(work, "BTCUSDT.json"), "w") as out:
    json.dump(instrument, out, indent=2)
    out.write("\n")
print("%d bars, %d .. %d (unix ms, close time)" % (len(rows), rows[0][0], rows[-1][0]))
PYEOF
sha256sum "$WORK/bars.csv"

rm -rf "$CATALOG"
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path "$CATALOG" --file "$WORK/BTCUSDT.json"
dotnet run --project src/Bytex.Cli -- catalog import-csv --path "$CATALOG" --file "$WORK/bars.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog info --path "$CATALOG"
