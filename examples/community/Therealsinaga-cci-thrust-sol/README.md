# CCI thrust with ADX regime gate (SOLUSDT 4h)

DoraHacks hackathon, **Community strategy** track. One original JSON strategy
document (`strategy.json`, schema 2.0), long only, Binance SOLUSDT 4-hour bars.

## Idea

A CCI reading above +100 is usually taught as "overbought, fade it". This
strategy does the opposite, but only when the regime says momentum is being
paid: it buys the bar where CCI(20) **crosses up through +100** (a thrust,
not a level), provided price is above EMA(100) and ADX(14) is above 20, so
the thrust happens inside an established uptrend rather than in chop. The
exit is mechanical and asymmetric: a wide 2×ATR stop, a 2.5R target, the
stop moved to breakeven after +1R, and a 42-bar (one week) time stop, so
winners are allowed to be several times the size of losers while stale
trades are cut. A 6-bar cooldown after a losing close stops the strategy
re-entering the same failed thrust repeatedly.

| Rule | Value |
| --- | --- |
| Market / timeframe | Binance SOLUSDT spot, 4h bars, long only |
| Entry (bar close) | CCI(20) crosses up through +100 **and** close > EMA(100) **and** ADX(14) > 20 **and** cooldown over |
| Sizing | 25% of free USDT balance per position, one position at a time |
| Stop | entry − 2 × ATR(14) |
| Target | +2.5R |
| Trail | stop to breakeven after +1R |
| Time stop | 42 bars |
| Cooldown | 6 bars after a losing close |

## Data

Binance Vision public monthly spot klines, SOLUSDT 4h, January 2023 to
November 2026 (47 monthly zips, 8,580 bars). The data itself is not
redistributed; `data-checksums.txt` holds the SHA-256 of every zip used.

```sh
for y in 2023 2024 2025 2026; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    [ "$y$m" = "202612" ] && continue
    curl -O "https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/4h/SOLUSDT-4h-$y-$m.zip"
  done
done
sha256sum -c data-checksums.txt   # hashes are listed with file names; adjust paths as needed
unzip -o 'SOLUSDT-4h-*.zip'
# Build one CSV with columns timestamp,open,high,low,close,volume (unix ms).
# Binance kline CSVs already start with those columns; keep the first six.
```

## Reproduce with the engine

Engine commit this was prepared against: `a0e400c` (main at preparation
time). From the repository root, with the CSV above saved as
`solusdt-4h.csv`:

```sh
# Instrument definition: solusdt-instrument.json in this directory carries the
# Binance spot SOLUSDT filters (tick 0.01, step 0.001, maker/taker fee 0.1%).
# It is added from JSON because `catalog fetch-instruments --venue BINANCE`
# was geo-blocked (HTTP 451) from the machine that produced result.json;
# on an unrestricted connection fetch-instruments gives the same instrument.
dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/Therealsinaga-cci-thrust-sol/solusdt-instrument.json
dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file solusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/SOLUSDT \
  --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/Therealsinaga-cci-thrust-sol/strategy.json --catalog ./catalog
dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/Therealsinaga-cci-thrust-sol/backtest.json --output ./reports
cp reports/cci-thrust-sol/result.json examples/community/Therealsinaga-cci-thrust-sol/result.json
```

`backtest.json` starts a 100,000 USDT cash account. Fees are the
instrument's maker/taker rates (0.1% per side, same assumption as the
Python mirror below). One CSV detail: Binance Vision switched kline
timestamps from milliseconds to microseconds in the 2025 files, so the
CSV build normalises timestamps above 10^14 back to milliseconds; the
result is 8,580 bars with no gaps or duplicates.

**Engine result (`result.json`, run 17 Dec 2026 on commit `a0e400c`,
.NET SDK 10.0.100; a rerun reproduced every figure exactly):**

- 297 orders, 97 positions, all closed (32 winners / 65 losers,
  33.0% win rate)
- Ending balance **111,543.89 USDT (+11.54%)**, realised PnL
  11,543.89 USDT, commissions 5,263.84 USDT
- Max drawdown 12,684.59 USDT (10.65%), profit factor 1.15,
  Sharpe 0.30, expectancy 119.01 USDT per position
- Average winner 2,723.69 USDT, average loser −1,163.30 USDT

The engine figures are lower than the Python mirror below (105 trades,
+16.44%). The difference is fill/indicator mechanics, not data: both ran
the same checksummed 8,580 bars at 0.1% fees, but the mirror enters at
the next bar's open and seeds its indicators its own way, while the
engine fills on its own event/fill model. The engine number is the
headline; the mirror is a cross-check that the idea is not an artefact
of one implementation.

## Independent Python mirror (sanity check, not the engine)

`python_backtest.py` re-implements the same rules in plain Python
(next-bar-open entry, stop assumed before target when both are touched in
one bar, 0.1% fee per side) so the idea can be checked without building
the engine. `python_result.json` holds the full output. Headline figures
on the window above, 100,000 USDT start:

- 105 trades, 29 wins / 76 losses (27.6% win rate)
- Ending balance **116,439.87 USDT (+16.44%)**, fees 5,880.05 USDT
- Max drawdown 11,882.63 USDT, profit factor 1.241
- Exits: 76 stop, 26 target, 3 time stop
- PnL by exit year: 2023 +11,235.13; 2024 +1,052.76; 2025 +7,406.51;
  2026 −3,254.57 USDT — the most recent year lost money.
- Buy-and-hold SOL over the same window was +627.88%; this strategy is a
  low-exposure momentum filter, not a way to beat holding SOL in a bull
  market, and it should not be read as one.

Parameter neighbourhood (same Python mirror, one change at a time):
EMA 50 +18.83%, EMA 150 +14.36%, ADX ≥ 15 +10.92%, ADX ≥ 25 +8.20%,
target 2R +8.96%, target 3R +15.74%, time stop 30 +11.50%, time stop 60
+13.38%, CCI period 14 +2.42%, CCI period 30 +1.96%, ATR stop 2.5×
+2.02%. Three neighbours lose money and are reported as-is: CCI threshold
80 −0.98%, CCI threshold 120 −4.09%, ATR stop 1.5× −9.51%. The +100
threshold and the wide stop are load-bearing, which is a fragility a
reviewer should weigh. The same parameters on ETHUSDT 4h lose −2.45%
(93 trades, profit factor 0.94), so this is a SOL-specific result, not a
general crypto momentum effect.

## Files

- `strategy.json` — the v2 strategy document.
- `backtest.json` — runnable engine backtest configuration.
- `result.json` — the engine's own output from the run above.
- `solusdt-instrument.json` — Binance spot SOLUSDT instrument definition
  for `catalog add-instrument` (see the geo-block note above).
- `data-checksums.txt` — SHA-256 of the 47 data zips.
- `python_backtest.py`, `python_result.json` — independent mirror and its
  output, for reviewers who want a second implementation.

AI disclosure: AI tools were used to draft the document, the Python mirror
and this README. Both sets of figures were produced by actually running
the code: `python_backtest.py` on the checksummed data, and the engine
backtest above on commit `a0e400c`, rerun once with identical results.
