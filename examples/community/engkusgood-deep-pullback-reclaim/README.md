# Deep pullback reclaim

Long-only BTC/USDT, 1-hour bars, JSON strategy document (Engine 1.0.1, schema 2.0).

## Idea

Most pullback strategies buy every dip. This one buys almost none of them.
It waits for a deep washout inside an established uptrend and then for the
first sign that sellers are done:

- **Trend gate:** close above EMA(200) on 1h bars (about 8 days).
- **Washout reclaim:** RSI(14) crosses back above 30 on a bar close. RSI
  below 30 in an uptrend is rare; the cross back up is the entry trigger,
  not the dip itself.
- One position at a time, long only, spot.

In the backtest window below, BTC fell from about 94,400 to 59,600 USDT
(-37% buy and hold). The strategy was in the market for 19 trades totalling
roughly 9 days out of 23 months. Doing nothing most of the time is the
strategy; the trend gate is what keeps it flat through a bear market.

## Risk rules

- Position size: risk 0.5% of balance per trade (`riskPercent`), capped at
  20% of balance notional (`maxPercentOfBalance`).
- Stop: 1.5 x ATR(14) below the fill (`risk.exit`, anchor `entry`).
  The sizing stop price is computed in the graph as close - 1.5 x ATR, so
  sizing and the protective stop use the same distance.
- Target: 2R. Stop moves to breakeven after +1R.
- Time stop: 72 bars (3 days). A reclaim that has not worked in 3 days is
  closed rather than held and hoped over.

## Backtest

Data: Binance spot BTCUSDT 1h klines, monthly archives from
data.binance.vision, 2025-01 through 2026-11. 16,776 bars,
2025-01-01T00:00Z to 2026-11-30T23:00Z, no gaps. The merged CSV used for
the run has SHA-256
`e02659ad7f7a9d65b2e0521ce1ede3bb712853f02ab3c8ba116cfd3587f6422e`.
Instrument: SIM BTCUSDT, price increment 0.01, size increment 0.00001,
maker/taker fee 0.1% each (see `instrument.json`). Starting balance
100,000 USDT, no BTC. Bar execution `ohlcPath`, positions closed at end.

Result (`result.json`, engine commit
`9a6856b11a0cf7aad80eb03e0866953200437563`):

| Figure | Value |
|---|---:|
| Positions (closed / open) | 19 (19 / 0) |
| Win rate | 42.1% (8 winners, 11 losers) |
| Ending balance | 101,022.43 USDT (+1.02%) |
| Fees paid | 768.96 USDT |
| Max drawdown | 1,423.59 USDT (1.40%) |
| Profit factor | 1.61 |
| Sharpe / Sortino | 0.43 / 0.77 |
| Expectancy | +53.81 USDT per position |
| Avg duration | 11.8 hours |

Buy and hold over the same bars: -36.9%. The honest reading is capital
preservation with a small positive return in a falling market, from a
small sample (19 trades). This is not evidence of a money printer.

### Sensitivity (same data, one parameter changed)

| Change | Positions | PnL | Max DD | Profit factor |
|---|---:|---:|---:|---:|
| Base (RSI 30, ATR 1.5, EMA 200) | 19 | +1,022.43 | 1,423.59 | 1.61 |
| RSI reclaim 28 | 12 | +985.40 | 792.06 | 2.06 |
| RSI reclaim 32 | 29 | -219.48 | 2,538.01 | 0.93 |
| RSI reclaim 35 | 50 | -2,044.44 | 3,872.37 | 0.68 |
| Stop 1.25 ATR | 20 | +1,154.22 | 1,220.19 | 1.79 |
| Stop 2.0 ATR | 19 | +1,096.97 | 1,063.77 | 1.55 |
| Trend EMA 150 | 10 | +242.67 | 714.08 | 1.25 |
| Trend EMA 250 | 24 | +672.78 | 1,905.10 | 1.29 |

The ATR stop distance and trend period sit on a plateau; the RSI reclaim
level does not. Raising it to 32 already turns the result negative,
because shallower dips in this window kept falling. 30 is the standard
oversold line, chosen before looking at the sensitivity table, but a
reviewer should treat the threshold as the fragile part of this entry.

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
dotnet build src/Bytex.Cli
CLI="dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll"

# 1. Data: download the 23 monthly archives and merge them
mkdir -p /tmp/btc && cd /tmp/btc
for y in 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  curl -sO https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$y-$m.zip
done; done
# (2026-12 does not exist yet; the run uses 2025-01..2026-11)
python3 - <<'PY'
import zipfile, glob, csv, io
rows = []
for f in sorted(glob.glob('BTCUSDT-1h-*.zip')):
    try: z = zipfile.ZipFile(f)
    except zipfile.BadZipFile: continue
    for r in csv.reader(io.StringIO(z.read(z.namelist()[0]).decode())):
        if r and r[0].isdigit():
            ts = int(r[0]); ts = ts // 1000 if ts > 10**15 else ts
            rows.append((ts, r[1], r[2], r[3], r[4], r[5]))
rows = sorted({r[0]: r for r in rows}.values())
with open('btcusdt-1h.csv', 'w', newline='') as fh:
    w = csv.writer(fh); w.writerow(['timestamp','open','high','low','close','volume']); w.writerows(rows)
print(len(rows), 'bars')
PY
cd -

# 2. Catalog, validate, backtest (run inside this directory)
cd examples/community/engkusgood-deep-pullback-reclaim
$CLI catalog add-instrument --path ./catalog --file instrument.json
$CLI catalog import-csv --path ./catalog --file /tmp/btc/btcusdt-1h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
$CLI documents validate --document strategy.json --catalog ./catalog
$CLI backtest --config backtest.json
```

Validation result on the submitted files: `valid (0 warnings)`, with and
without the catalog. Rerunning the backtest reproduces every figure in the
table above exactly (19 positions, ending balance 101,022.42855743 USDT).

## Notes

- AI tools were used to write the strategy document and this README. The
  strategy was validated and backtested locally with the engine CLI before
  submitting, and the numbers above are from that run.
- No live trading, no exchange account, no API keys: public archive data
  and the simulated venue only.
