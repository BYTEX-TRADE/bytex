# ATR-depth pullback (Thabiiey411beta)

A long-only daily pullback strategy that measures how far price has fallen in
volatility units instead of percent or oscillator points, and refuses to buy
both shallow dips and collapses.

## Idea

Most dip-buying rules trigger on a fixed percentage drop or an RSI reading.
Both mean different things in quiet and violent markets. This strategy defines
pullback depth as

```
depth = (prior 20-day high - close) / ATR(14)
```

and only buys inside a band: deep enough to be a real pullback
(`depth >= 2.5 ATR`), not so deep that the move is more likely a breakdown
than a dip (`depth <= 6 ATR`), and only while the longer trend is intact
(close above the 100-day SMA). The upper bound is the risk feature: it is what
stops the strategy averaging into a crash.

## Market and timeframe

- Instrument: `bx-market:v2/OKX/ETH-USDT` (OKX spot ETH/USDT)
- Candles: daily, `bx-candle:v2/OKX/ETH-USDT/day/1/last/provider`
- Evaluation: on each daily bar close

## Entry, exit, sizing, risk

Entry (all must hold at the daily close, and the account must be flat):

- pullback depth between 2.5 and 6 ATR below the prior 20-day high
  (the current bar is excluded from the range);
- close above the 100-day SMA;
- not inside the 5-bar cooldown that follows a losing close.

Exit (`risk.exit`):

- stop 1.5 ATR below entry, resting at the venue;
- target 2R;
- stop trails to breakeven after +1R;
- time stop after 15 bars, so a pullback that does not recover is closed
  rather than held on hope.

Sizing and risk rules:

- `riskPercent` sizing: a stop-out costs 1% of the balance;
- position notional capped at 25% of the free balance, so a tight stop can
  never turn "risk 1%" into "hold the whole account";
- one position at a time (`onlyWhenFlat`, entry/manage phases);
- 5-bar cooldown after a losing close.

All figures above are document parameters (`rangeBars`, `minDepthAtr`,
`maxDepthAtr`, `trendSma`, `stopAtr`, `targetR`, `riskPct`, `timeStopBars`,
`cooldownBars`) and can be swept without editing the graph.

## Backtest

Configuration: `backtest.json` in this directory. Simulated OKX cash account,
10,000 USDT starting balance, netting, `ohlcPath` bar execution, flat 0.1%
fee on every fill (`feeModel: percent, rate 0.001`, the OKX spot taker rate).
No parameter overrides; the document defaults above are what ran.

Data: 1,299 confirmed daily ETH-USDT bars from the OKX public REST API
(`GET /api/v5/market/history-candles?instId=ETH-USDT&bar=1Dutc`, paged with
`after`, unconfirmed final bar dropped), 2023-05-31 to 2026-12-19 UTC.
The CSV used for the run hashes to
`sha256 da6e14c7129d98e7799804eaace0a07a4faf770533a445874b113c913a978062`
(columns `timestamp,open,high,low,close,volume`, ISO-8601 UTC timestamps).
OKX public candle history is free to fetch without an account; re-fetching
later returns the same confirmed bars for this window, so the checksum is a
cross-check, not a gate.

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.

Result (`result.json` in this directory, currency USDT throughout):

| Figure | Value |
| --- | --- |
| Period | 2023-05-31 to 2026-12-19 (1,299 daily bars) |
| Orders | 71 |
| Positions | 22 closed, 0 open |
| Win rate | 50.0% (11 winners, 11 losers) |
| Starting balance | 10,000.00 USDT |
| Ending balance | 10,306.53 USDT |
| Net PnL | +306.53 USDT (+3.07%), all realized |
| Fees paid | 61.48 USDT |
| Max drawdown | 358.96 USDT (3.57%) |
| Profit factor | 1.26 |
| Sharpe / Sortino | 0.27 / 0.40 |
| Expectancy | +13.93 USDT per position |
| Average winner / loser | +133.10 / -105.24 USDT |
| Largest winner | +205.09 USDT |

For scale: ETH itself fell from 1,873.51 to 1,564.29 USDT over the same
window (about -16.5% buy-and-hold). The strategy was in the market for 22
positions averaging about 7 days, and its losing positions cluster near
-100 USDT, which is the 1% risk budget doing its job; winners reach about
+200 USDT at the 2R target. This is a modest, risk-first result over one
market and one window, not a claim of a durable edge: 22 trades is a small
sample, daily-bar fills are simulated, and the parameters were chosen from
the design above rather than optimized on this data.

## Reproduce

From the repository root:

```sh
# 1. Validate the document (same check CI runs)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Thabiiey411beta-atr-depth-pullback/strategy.json

# 2. Prepare the catalog: OKX instrument definitions, then the daily bars.
#    Fetch eth-usdt-1d-okx.csv from the OKX public API as described above
#    (1,299 confirmed bars, 2023-05-31..2026-12-19, sha256 in the text).
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file eth-usdt-1d-okx.csv --kind bars \
  --instrument bx-market:v2/OKX/ETH-USDT \
  --candle-series bx-candle:v2/OKX/ETH-USDT/day/1/last/provider

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Thabiiey411beta-atr-depth-pullback/backtest.json \
  --output ./reports
```

The run writes `reports/thabiiey411beta-atr-depth-pullback/result.json`.
Rerunning it reproduces every figure in the table above exactly (only the
run timestamps and elapsed time differ); that was verified before submission.
