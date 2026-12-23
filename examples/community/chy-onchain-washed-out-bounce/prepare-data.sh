#!/usr/bin/env bash
# Downloads Binance public spot klines (BTCUSDT, 15m, Jan-Nov 2025) from
# data.binance.vision, verifies each zip against its published SHA-256,
# and writes btcusdt-15m-2025.csv next to this script with columns
# timestamp,open,high,low,close,volume (timestamp in unix milliseconds).
# Binance switched kline timestamps from milliseconds to microseconds
# during 2025, so timestamps are normalised by magnitude.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p data && cd data
for m in 01 02 03 04 05 06 07 08 09 10 11; do
  f="BTCUSDT-15m-2025-$m.zip"
  [ -f "$f" ] || curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/$f"
  [ -f "$f.CHECKSUM" ] || curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/$f.CHECKSUM"
done
sha256sum -c ./*.CHECKSUM
for m in 01 02 03 04 05 06 07 08 09 10 11; do unzip -p "BTCUSDT-15m-2025-$m.zip"; done > all.csv
python3 - <<'PY'
import csv
rows = list(csv.reader(open('all.csv')))
out = []
for r in rows:
    ts = int(r[0])
    while ts > 10**14:
        ts //= 1000
    out.append([ts] + r[1:6])
out.sort(key=lambda x: x[0])
with open('../btcusdt-15m-2025.csv', 'w', newline='') as f:
    w = csv.writer(f)
    w.writerow(['timestamp', 'open', 'high', 'low', 'close', 'volume'])
    w.writerows(out)
print(f'wrote {len(out)} bars')
PY
