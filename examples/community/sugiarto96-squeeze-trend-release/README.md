# Squeeze trend release

Long-only daily BTC/USDT strategy as an Engine version 2 strategy document
(`strategy.json`, no C#). It combines three ideas that each filter a different
failure mode of a plain breakout:

1. **Volatility compression first.** A squeeze is Bollinger Bands (20, 2σ)
   sitting entirely inside a Keltner Channel (20, 1.5×ATR10). The squeeze must
   persist for `squeezeBars` (default 3) consecutive daily bars; a latch then
   remembers it, so the entry can fire on the release bar even though the bands
   have already started expanding.
2. **Release in the trend direction.** Entry is the first daily close crossing
   above the upper Bollinger band while price is above the `trendPeriod`
   (default 20) EMA, ADX(14) is at least `adxFloor` (default 25), and +DI is
   above −DI. A squeeze that releases into a weak or falling trend is skipped.
3. **Defined risk before size.** The stop sits `stopAtr` (default 3) ATR(14)
   below the Bollinger midline at entry. Position size risks `riskPct`
   (default 1%) of the balance on that stop, capped at 25% of balance in
   notional. The target is 2.5R, the stop trails to breakeven after 1R, a
   40-bar time stop closes stale trades, and a 5-bar cooldown follows a losing
   close. One position at a time (`onlyWhenFlat`).

Market: OKX BTC-USDT spot, daily (1Dutc) bars. Long only, market orders.

## Backtest

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.100,
Ubuntu 24.04.5 LTS x86_64. Data: 1,199 completed OKX BTC-USDT daily bars,
2023-09-06 to 2026-12-17 UTC, from the public OKX history-candles endpoint
(no key). The CSV used (columns `timestamp,open,high,low,close,volume`,
`timestamp` in unix ms) has sha256
`80346faa3a785bb65182200355fd0c5a7b31a47bcfa88e2a10376743280bc515`.
Starting balance 100,000 USDT, cash account, engine default fee/fill model
for the OKX instrument. No seed: the run is deterministic, and rerunning it
reproduced every figure below exactly (only run timestamps/elapsed differ).

Figures to check in `result.json` (USDT):

| Figure | Value |
| --- | --- |
| Iterations (bars) | 1,199 |
| Orders | 33 |
| Positions (closed / open) | 9 / 0 |
| Winners / losers | 7 / 2 |
| Ending balance | 111,015.28 |
| Total PnL | +11,015.28 (+11.02%) |
| Fees | 359.97 |
| Max drawdown | 7,069.80 (6.08%) |
| Sharpe / profit factor | 0.61 / 2.95 |

Honest caveats: 9 trades is a small sample, and the defaults were chosen after
a small parameter exploration on this same window (squeeze length, ADX floor,
stop width, trend period), so treat the result as in-sample. Nearby settings
were mostly positive but weaker — e.g. trend EMA 50 instead of 20 gave
+1.15%, and a 0.5 ATR stop lost money — which says the wide stop and the
trend filter are doing the work, not the squeeze alone. This is a research
backtest, not financial advice.

## Reproduce

From the repository root, fetch the instrument definitions and the public
daily bars, import them, validate, then run:

```sh
bytex catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
# download completed BTC-USDT 1Dutc candles from the public OKX
# history-candles endpoint into btc-usdt-1d-okx.csv with header
# timestamp,open,high,low,close,volume (timestamp in unix ms)
bytex catalog import-csv --path ./catalog --file btc-usdt-1d-okx.csv \
  --kind bars --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/day/1/last/provider \
  --timestamp-format unix_ms
bytex documents validate \
  --document examples/community/sugiarto96-squeeze-trend-release/strategy.json \
  --catalog ./catalog
bytex backtest \
  --config examples/community/sugiarto96-squeeze-trend-release/backtest.json \
  --output ./reports
```

`documents validate` reported `valid (0 warnings)` for the submitted
document against that catalog. The backtest writes
`reports/sugiarto96-squeeze-trend-release/result.json`; the copy submitted
here is that file from the run reported above.

AI use: yes — an AI assistant helped design the document and run the
backtest; every figure above comes from actually running the engine on the
data described.
