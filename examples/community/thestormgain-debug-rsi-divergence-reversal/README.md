# RSI divergence reversal

A counter-trend reversal entry as a strategy document. It does not buy the
fall itself; it waits for momentum to stop confirming the fall, then for the
first sign of a turn.

## Idea

- **Exhaustion:** bullish RSI divergence — price makes a lower low over a
  30-bar lookback while RSI(14) makes a higher low. Sellers are pushing price
  to new lows with less momentum behind each push.
- **Confirmation:** RSI then recovers back up through 25. Divergence alone
  fired far too often in testing (dozens of knife-catching entries); the
  recovery cross is what turns "exhaustion" into an entry.
- **No trend filter, on purpose:** this is a reversal strategy, the opposite
  family from trend pullbacks. Adding an EMA trend gate was tested and left
  0-5 trades in this window — too thin to mean anything.

## Entry and exit

- Entry: market buy on the bar close where divergence holds and RSI crosses
  up through 25, only while flat, with a 240-bar (2.5-day) cooldown after a
  losing trade.
- Sizing: risk 1% of balance against the stop distance, capped at 25% of the
  free balance in one position.
- Stop: 3.5 x ATR(14) below the fill — wide, because divergence entries are
  early by construction. Target: 2.5R. After 1R the stop trails to breakeven.
  Time stop: 192 bars (two days); a reversal that has not worked by then is
  not working.

## Parameters

`divLookback` 30, `rsiPeriod` 14, `rsiTrigger` 25, `atrMult` 3.5,
`targetR` 2.5, `riskPct` 1. Round values. A sweep over the same window
(lookback 20/30/50, trigger 25/30, ATR 2.5/3/3.5/4, target 2/2.5/3R) is
mostly negative in this downtrend — the naive divergence-only version lost
about 6% — and the defaults sit in the least-bad neighbourhood (wider stops
and deeper oversold triggers helped consistently), not on a spike. Treat
the result as "capital mostly preserved against a -24% market", not as an
edge claim.

## Result (see `result.json`)

15 positions (7 winners), 49 orders, flat at the end. Final balance
99,575.82 USDT from 100,000 (**-424.18 USDT, -0.42%**), max drawdown
2,432.18 USDT (2.38%), fees 741.86 USDT, profit factor 0.87, expectancy
-28.28 USDT per position.

## Data and reproduction

Market data is real, archived public data: OKX spot `BTC-USDT`, 15-minute
candles, 2026-09-01T00:00Z to 2026-12-01T00:00Z (8,736 bars, no gaps), fetched
from the OKX public `history-candles` API (no key needed). The CSV used here
(`timestamp,open,high,low,close,volume`, unix milliseconds) has SHA-256
`d8ef486eb3a919b92a81bf93f3aad9aa12db2185b0ad7cce7daa671ca3e5cd5b`.
BTC fell about 24% over this window (roughly 78,700 to 59,600 USDT), so a
long-only strategy is being tested against a downtrend; judge the drawdown
and trade count alongside the P&L.

From the repository root:

```sh
# 1. Prepare the catalog (instrument definitions from OKX, then the bars)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-okx-15m.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/minute/15/last/provider \
  --timestamp-format unix_ms

# 2. Validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/thestormgain-debug-rsi-divergence-reversal/strategy.json --catalog ./catalog

# 3. Run the backtest (writes reports/rsi-divergence-reversal/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/thestormgain-debug-rsi-divergence-reversal/backtest.json --output ./reports
```

`backtest.json` starts a simulated OKX cash account with 100,000 USDT, no BTC,
and the instrument's own maker/taker fees from the catalog. The submitted
`result.json` is the output of that exact configuration; rerunning it
reproduces the figures below exactly (verified twice, identical positions,
orders and currency statistics). Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
