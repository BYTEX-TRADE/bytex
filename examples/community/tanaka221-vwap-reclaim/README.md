# VWAP reclaim with money-flow confirmation

A long-only intraday strategy document (JSON, no C#) for the BYTEX engine.
It buys a *reclaim* of the daily VWAP, but only when money flow and trend
strength already agree, and it protects every trade with a percent stop, a
2R target, a breakeven trail, a time stop, and a cooldown after losses.

## The idea

Price crossing back above the daily VWAP is a weak signal on its own: in a
downtrend it happens on every dead-cat bounce. This strategy treats the
reclaim as a trigger, not a reason, and asks three independent questions
before buying:

1. **Is money actually flowing in?** Money Flow Index (14) must be above 55,
   so volume-weighted buying pressure is already positive at the reclaim.
2. **Is the directional trend up?** The +DI line must lead the -DI line
   (ADX indicator, period 14).
3. **Is there a trend at all?** ADX must be above 18, which filters out
   sideways chop where VWAP reclaims whipsaw.

Only when the close crosses above VWAP on a bar close *and* all three
filters pass does the strategy buy at market, sized at 10% of the free
quote balance, one position at a time (`onlyWhenFlat`).

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget by editing the one
  `marketKey` in `strategy.json`).
- Input: 1-minute bars, last price, evaluated on bar close.
- Direction: long only, spot-safe (no shorting).

## Entry and exit rules

| Rule | Value (parameter) |
| --- | --- |
| Entry trigger | Close crosses above daily VWAP (`cond.cross`, bar-close confirm) |
| Money-flow filter | MFI(14) > 55 (`mfiFloor`) |
| Direction filter | +DI > -DI |
| Trend filter | ADX(14) > 18 (`adxFloor`) |
| Position size | 10% of free balance (`sizePct`), max one position |
| Stop loss | 1.2% below entry (`stopPct`) |
| Take profit | 2R (`targetR`) |
| Trail | Stop moves to breakeven after +1R |
| Time stop | 360 bars (`timeStopBars`) |
| Cooldown | No new entry for 30 bars after a losing trade (`cooldownBars`) |

All numbers above are document parameters, so a sweep can vary them without
editing the graph.

## How to reproduce the reported result

Engine commit used: `3019939dab7045b6fc9102ba1a93f1e6407f760e`
(.NET SDK 10.0.405, Ubuntu 24.04 x86_64).

The backtest data is the engine's own synthetic sample catalog: a seeded
random walk (seed 7, start price 50,000), **not real market data**. The
generator has a slight upward drift, so a long-only strategy is flattered by
construction; the figures below prove the document runs and reproduces,
not that the idea is profitable on a real venue.

From the repository root, with this directory copied to
`examples/community/tanaka221-vwap-reclaim/`:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tanaka221-vwap-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tanaka221-vwap-reclaim/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account with 1,000,000 USDT and 10 BTC,
replays the 20,000 one-minute bars (2025-01-01 to 2025-01-14 UTC in the
synthetic series), and uses the engine's default fee/fill simulation
(ohlcPath bar execution). The engine writes
`reports/tanaka221-vwap-reclaim/result.json`; the copy submitted here is
that file. Rerunning reproduces every figure except the run timestamps and
elapsed time.

## Reported result (synthetic data, USDT)

| Figure | Value |
| --- | --- |
| Bars replayed | 20,000 |
| Orders | 58 |
| Positions (all closed) | 16 |
| Winners / losers | 13 / 3 (win rate 81.25%) |
| Ending balance | 1,014,162.18 USDT (start 1,000,000) |
| Realized PnL | +14,162.18 USDT (+1.42%) |
| Commissions paid | 3,237.35 USDT |
| Max drawdown | 1,821.23 USDT (0.18%) |
| Profit factor | 5.90 |
| Average position duration | 5h 10m |

Validation: `documents validate` passes with 0 warnings, with and without
the catalog check.

## Honest limitations

- 16 positions is a small sample, and the data is a seeded random walk with
  upward drift, so the win rate says little about live behaviour. Before
  any live use this needs a backtest on real archived bars, a parameter
  sweep, and a sandbox run.
- The percent stop does not adapt to volatility; in a fast market 1.2% can
  be inside one bar's range. An ATR-anchored stop is the obvious next step.
- VWAP resets daily, so reclaims in the first bars of a session are noisy;
  the ADX/MFI filters only partly cover that.

## AI disclosure

This strategy document, README, and backtest were prepared with AI
assistance and then actually built, validated, and run by the submitter;
every figure above comes from the submitted `result.json`.
