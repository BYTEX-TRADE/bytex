#!/usr/bin/env bash
# Downloads Binance spot BTCUSDT 15m monthly archives (2025-01..2025-06) from
# data.binance.vision, aggregates them to 1h bars, and imports them into ./catalog.
# Run from this directory with the Bytex repo built (dotnet on PATH).
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p data
for m in 01 02 03 04 05 06; do
  curl -sSL -o "data/btc-15m-2025-$m.zip" \
    "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/BTCUSDT-15m-2025-$m.zip"
  unzip -o -q "data/btc-15m-2025-$m.zip" -d data
done
python3 - <<'PY'
import csv, glob
rows = []
for f in sorted(glob.glob('data/BTCUSDT-15m-2025-*.csv')):
    for r in csv.reader(open(f)):
        rows.append([int(r[0]) // 1000, float(r[1]), float(r[2]), float(r[3]), float(r[4]), float(r[5])])
rows.sort()
out = []
for i in range(0, len(rows) - 3, 4):
    g = rows[i:i + 4]
    out.append([g[0][0], g[0][1], max(r[2] for r in g), min(r[3] for r in g), g[-1][4], sum(r[5] for r in g)])
with open('data/btc-usdt-1h-2025H1.csv', 'w', newline='') as o:
    w = csv.writer(o)
    w.writerow(['timestamp', 'open', 'high', 'low', 'close', 'volume'])
    w.writerows(out)
print(len(out), '1h bars')
PY
cat > data/btcusdt.json <<'JSON'
{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}
JSON
# Manual instrument definition: catalog fetch-instruments --venue BINANCE returns
# HTTP 451 (restricted location) from some networks; the values above are the
# published BTCUSDT spot precisions and the standard 0.1% fee tier.
dotnet run --project ../../src/Bytex.Cli -- catalog add-instrument -p ./catalog -f data/btcusdt.json
dotnet run --project ../../src/Bytex.Cli -- catalog import-csv -p ./catalog \
  -f data/btc-usdt-1h-2025H1.csv -k bars -i bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
