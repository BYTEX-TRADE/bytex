# RSI washout bounce in an uptrend

A community strategy for BYTEX: buy a short-term oversold washout only while
the larger trend is up, instead of catching every dip.

## Idea

Mean reversion works when the dip is a pause, not a reversal. This strategy
separates the two with a trend filter:

- **Market / input:** BTCUSDT, 1-minute bars (`bx-market:v2/SIM/BTCUSDT`).
- **Entry (all must hold):**
  - close above the 120-bar EMA (the larger trend is up), and
  - RSI(14) below 32 for two consecutive bars (a washout, not a one-bar spike).
  - Market buy, fixed 0.25 BTC, only when flat.
- **Exit (first to fire):**
  - 0.8% stop or 1.6% target from the fill (`risk.exit`), or
  - RSI(14) recovering above 60 (`act.close`).
- **Sizing / risk:** fixed 0.25 BTC per trade, one position at a time, no
  averaging down. Worst case per trade is the 0.8% stop plus fees.

All numbers above are document parameters (`trendPeriod`, `rsiPeriod`,
`rsiEntry`, `rsiExit`, `stopPercent`, `targetPercent`, `size`) and can be
swept without editing the graph.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405.
Data is the repository's seeded synthetic sample (random-walk minute bars
written by the examples program), so any reviewer gets byte-identical input:

```sh
# from the repository root
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lp727398-rsi-washout-uptrend/strategy.json

cd examples/community/lp727398-rsi-washout-uptrend
dotnet run --project ../../Bytex.Examples -- write-sample-catalog ./catalog 100000
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`backtest.json` is the runnable configuration: SIM cash account,
1,000,000 USDT + 10 BTC starting balances, 100,000 one-minute bars
(2025-01-01T00:01Z to 2025-03-11T10:40Z), default simulated fill/fee model,
no parameter overrides.

## Reported figures (check these in `result.json`)

From the run above (`result.json` in this directory):

| Figure | Value |
| --- | --- |
| Iterations | 100,000 bars |
| Orders / positions | 99 / 25 (25 closed, 0 open) |
| Win rate | 56.0% (14 winners, 11 losers) |
| Ending balance | 999,235.10 USDT (start 1,000,000.00) |
| Realized PnL | -764.90 USDT (-0.08%) |
| Commissions | 5,811.77 USDT |
| Max drawdown | 3,310.94 USDT (0.33%) |
| Profit factor | 0.76 |

Honest read: on this synthetic series the entries themselves are roughly
breakeven-to-positive before costs (gross PnL about +5,047 USDT), and taker
fees at 0.25 BTC per trade eat all of it. The strategy is a starting point
for fee-aware tuning (smaller size, maker entries, wider target), not a
claim of edge. Figures are in USDT; BTC balance is unchanged at 10.00.
