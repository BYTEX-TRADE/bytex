#!/usr/bin/env bash
# Downloads Binance public BTCUSDT 1-hour spot klines (2023-01 .. 2024-12) from
# data.binance.vision, checks each archive against Binance's published SHA-256,
# re-stamps every bar on its CLOSE time (Bytex's default bar convention) and
# imports the result into ./catalog-red-streak-fade with the Bytex CLI.
# Run from the repository root. Needs: bash, curl, unzip, sha256sum, python3, dotnet.
set -euo pipefail

SYMBOL=BTCUSDT
INTERVAL=1h
WORK=./.red-streak-fade-data
CATALOG=./catalog-red-streak-fade
BASE=https://data.binance.vision/data/spot/monthly/klines/$SYMBOL/$INTERVAL

mkdir -p "$WORK"
for y in 2023 2024; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    f="$SYMBOL-$INTERVAL-$y-$m.zip"
    [ -f "$WORK/$f" ] || curl -fsSL "$BASE/$f" -o "$WORK/$f"
    [ -f "$WORK/$f.CHECKSUM" ] || curl -fsSL "$BASE/$f.CHECKSUM" -o "$WORK/$f.CHECKSUM"
    (cd "$WORK" && sha256sum -c "$f.CHECKSUM" >/dev/null)
    unzip -o -q "$WORK/$f" -d "$WORK"
  done
done

# Binance rows: open_time_ms,open,high,low,close,volume,close_time_ms,...
# Bytex stamps a time bar on its close, so the timestamp written is open_time + 1h.
python3 - "$WORK" "$SYMBOL" "$INTERVAL" <<'PY'
import csv, glob, os, sys
work, symbol, interval = sys.argv[1:4]
rows = []
for path in sorted(glob.glob(os.path.join(work, symbol + "-" + interval + "-*.csv"))):
    with open(path, newline="") as fh:
        for r in csv.reader(fh):
            if not r or not r[0].isdigit():
                continue
            rows.append((int(r[0]) + 3600000, r[1], r[2], r[3], r[4], r[5]))
rows.sort()
with open(os.path.join(work, "bars.csv"), "w", newline="") as out:
    w = csv.writer(out, lineterminator="\n")
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)
print("%d bars, %d .. %d (unix ms, close time)" % (len(rows), rows[0][0], rows[-1][0]))
PY
sha256sum "$WORK/bars.csv"

rm -rf "$CATALOG"
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path "$CATALOG" --venue BINANCE --quote USDT --instrument-type Spot
dotnet run --project src/Bytex.Cli -- catalog import-csv --path "$CATALOG" --file "$WORK/bars.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog info --path "$CATALOG"
