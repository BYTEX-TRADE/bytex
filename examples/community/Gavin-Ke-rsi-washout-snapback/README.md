# RSI washout snap-back in an uptrend

Community strategy for the Bytex Open-Source Trading Engine Hackathon
(community strategy track). Author: **Gavin-Ke**. AI disclosure: written with
AI assistance; the document was validated and the backtest below was actually
run with the engine in this repository before submission.

## The idea

Mean reversion fails most often when it fights a downtrend, so this strategy
only buys a washout **inside an intact uptrend**:

- **Trend filter:** close is above the 60-bar EMA.
- **Washout trigger:** RSI(7) stays below 35 for 2 consecutive bars — the dip
  has to persist, not just spike, before any order is placed.
- **Entry:** market buy, sized at 12% of balance (hard-capped at 15%),
  only when flat.
- **Exit (`risk.exit`):** stop 1.8×ATR(14) below entry, target at 1.6R,
  stop trailed to breakeven after 0.8R, and a 240-bar time stop so a dip
  that never snaps back cannot sit open forever.

Market: `SIM/BTCUSDT`, 1-minute bars. All thresholds are document
parameters (`trendPeriod`, `rsiPeriod`, `rsiWashout`, `holdBars`, `atrStop`,
`sizePct`), so a sweep can vary them without editing the graph.

## Reproduce the run

Engine commit used: `a0e400c` ("Hackathon (#2)"). Data is the repository's
own synthetic sample catalog — the seeded random walk from
`examples/Bytex.Examples` (`TestData.RandomWalkBars`, seed 7, start price
50,000) — so anyone can regenerate the exact input; no external data, no
subscription. From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Gavin-Ke-rsi-washout-snapback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Gavin-Ke-rsi-washout-snapback/backtest.json --output ./reports
```

Validation result: `valid (0 warnings)`, with and without the catalog.
Starting balances: 1,000,000 USDT + 10 BTC; venue `SIM`, cash account;
fees/fills are the engine's simulated defaults for that instrument
(0.1% maker/taker in `TestData.BtcUsdt`).

## Reported figures (from `result.json`, USDT)

| Figure | Value |
|---|---|
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Orders / positions | 218 / 68 (68 closed, 0 open) |
| Win rate | 67.6% (46 winners, 22 losers) |
| Ending balance | 1,001,931.10 (start 1,000,000.00) |
| Net PnL | +1,931.10 (+0.19%), all realised |
| Fees paid | 16,372.64 |
| Max drawdown | 2,940.90 (0.29%) |
| Sharpe / profit factor | 2.09 / 1.25 |

Honest caveats: this is **synthetic seeded data with a slight upward drift**
(the generator's drift term is centred above zero), so the run proves the
document executes, sizes, stops, targets and time-stops as designed — it is
not evidence the strategy is profitable on a real market. Fees are the
dominant cost (16,372.64 USDT against 1,931.10 net), which is exactly what a
reviewer should check first before pointing this at live data; a smaller
`sizePct` or a higher timeframe would cut fee drag per trade.
