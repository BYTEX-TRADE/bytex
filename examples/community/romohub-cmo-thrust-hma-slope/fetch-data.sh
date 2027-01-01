#!/usr/bin/env bash
# Downloads Binance public BTCUSDT 1h spot klines for 2025, verifies the
# published SHA-256 checksums, and builds the 4h CSV used by backtest.json.
set -euo pipefail
mkdir -p data && cd data
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-$m.zip"
  curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-$m.zip.CHECKSUM"
done
sha256sum -c ./*.CHECKSUM
for z in BTCUSDT-1h-2025-*.zip; do unzip -p "$z"; done > btcusdt-1h-2025-raw.csv
python3 - <<'PY'
import csv
rows = list(csv.reader(open('btcusdt-1h-2025-raw.csv')))
hourly = []
for r in rows:
    if not r or not r[0].isdigit():
        continue
    ts = int(r[0])
    if ts > 10**15:
        ts //= 1000
    hourly.append([ts, r[1], r[2], r[3], r[4], r[5]])
assert len(hourly) == 8760, len(hourly)
with open('btcusdt-4h-2025.csv', 'w', newline='') as f:
    w = csv.writer(f)
    w.writerow(['timestamp', 'open', 'high', 'low', 'close', 'volume'])
    for i in range(0, len(hourly) - 3, 4):
        g = hourly[i:i + 4]
        w.writerow([g[0][0], g[0][1],
                    str(max(float(r[2]) for r in g)),
                    str(min(float(r[3]) for r in g)),
                    g[-1][4],
                    str(sum(float(r[5]) for r in g))])
print('wrote data/btcusdt-4h-2025.csv (2190 bars)')
PY
