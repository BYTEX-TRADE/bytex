# EMA pullback rider

A trend-following long strategy for BTCUSDT on 1-minute bars: only trade with
the trend, buy the pullback to the fast EMA, and let the winners run on an
ATR trailing stop with no fixed target. It is a different idea from both
built-in trend strategies and from the author's earlier Bollinger snap-back
(mean-reversion) — different indicators, different entry, different exit and
different risk rule — so it is not a parameter tweak of any existing strategy.

## Idea

In an uptrend, price repeatedly dips toward its fast moving average and then
resumes upward. The strategy does not chase breakouts and does not buy
weakness: it waits for the dip to end. The trend is defined by the EMA pair
itself — fast EMA (20) above slow EMA (50) — and the entry is the bar where
the close crosses back **up** through the fast EMA, which says the pullback
is over and the trend leg has resumed. The exit is the other half of the
idea: there is no fixed profit target, because a trend leg has no known
length. The position is protected by a stop under the slow EMA (the trend is
broken if price closes there) and, once the trade is 1R in profit, by an ATR
trailing stop 2 ATR behind the close, so a winning leg is ridden for as long
as the trend lasts and a dead leg is cut by the trail or the time stop.

## Market, timeframe, entry and exit

- Market: BTCUSDT, simulated venue `SIM`, 1-minute bars (`bx-market:v2/SIM/BTCUSDT`).
- Entry (both must hold, long only, only when flat):
  - close crosses above the fast EMA (20 bars), and
  - fast EMA (20) is above slow EMA (50) — the uptrend filter.
- Exit, whichever comes first:
  - the protective stop: slow EMA (50) minus 1 × ATR(14), placed by
    `risk.exit` when the position opens, or
  - the ATR trailing stop: once the trade is 1R in profit, the stop trails
    2 × ATR(14) behind the bar close and never loosens, or
  - a 480-bar (8-hour) time stop.
- Sizing and risk: 1% of the balance risked per trade against the stop
  distance (`riskPercent`), capped at 10% of the free balance in any one
  position (`maxPercentOfBalance`) — deliberately tighter than the 25% cap
  used in some other documents, because the fee per trade is about 0.1% of
  notional per side and a 10% cap keeps the round-trip fee near 200 USDT
  against an average winner above 1,100 USDT. Starting balances:
  1,000,000 USDT + 10 BTC. No shorting, no leverage, no martingale, no
  averaging down.

## How it differs from the built-in strategies and from Bollinger snap-back

- `breakout-retest` buys a close **above** the 20-bar range high, targets
  2R and trails to breakeven. This strategy never buys a breakout: it buys
  a close coming back up through the fast EMA **inside** an existing
  uptrend, has no fixed R target at all, and trails 2 ATR behind the close
  instead of to breakeven.
- `ema-cross` (and the C# `EmaCross` example) buys every fast-over-slow
  crossover and exits on the cross back. This strategy does not trade the
  crossover: the EMA pair is only a filter, the entry is the pullback
  cross of price over the fast EMA, and the exit is a trailing stop, not a
  crossover.
- `support-bounce` waits for price to hold above the range low for several
  bars. This strategy enters on the first close back above the fast EMA —
  no hold-for-N-bars confirmation — and its stop sits under the slow EMA,
  not under a range low.
- Bollinger snap-back (the author's first community entry,
  `draxster12-bollinger-snapback`) is mean-reversion: it buys weakness
  coming back up through the **lower** Bollinger band with RSI below 35
  and exits at the mean. This strategy buys strength resuming after a
  pullback, uses no Bollinger bands and no RSI, and exits on a trailing
  stop rather than at a mean.

## Results (honest numbers)

Run on the generated sample catalog below. All figures are USDT unless noted;
prices are USDT per BTC. `result.json` in this directory is the Engine's JSON
result from the exact `backtest.json` next to it; rerunning reproduces it.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01 00:01 → 2025-01-04 11:20 UTC (5,000 1-min bars) |
| Orders (fills) | 35 |
| Positions | 10 (9 closed, 1 open) |
| Win rate | 77.8% (7 winners, 2 losers) |
| Final account | 955,398.83 USDT cash (from 1,000,000.00) + 10.88 BTC (from 10.00) |
| Total PnL | +6,122.73 USDT (+0.61%) — realized +5,883.10, unrealized +239.62 |
| Fees (commissions) | 1,962.67 USDT |
| Max drawdown | 2,056.21 USDT (0.21%) |
| Average winner / loser | +1,152.59 / −946.18 USDT |
| Largest winner / loser | +2,006.85 / −1,514.08 USDT |
| Average hold | 8 h 01 min 33 s |
| Sharpe / Sortino / profit factor | 7.98 / 37.38 / 4.26 |
| Expectancy | +686.20 USDT per trade |

### Where it stands

- EMA-cross baseline (same data, same account): 178 orders, 86 positions,
  22.1% win rate, PnL −2,000.33 USDT, fees 4,544.20. This strategy trades
  far less often, wins far more often, and is profitable where the baseline
  loses.
- Breakout-retest (same data): 27 orders, 9 positions, 100% win rate,
  PnL +96,035.20 USDT. That number is much larger in absolute terms, but
  it is not directly comparable: the built-in document sizes with an
  uncapped `riskPercent` rule, so its positions grew to about 28 BTC, while
  this strategy caps every position at 10% of the balance (about 2 BTC).
  Per unit of risk the picture is closer — this strategy's profit factor
  is 4.26 with a 0.21% max drawdown against breakout-retest's 2.35%
  drawdown — and breakout-retest's 100% win rate on 8 closed trades is
  flattered by the sample data (see caveats).
- Bollinger snap-back (same data, author's first entry): 89 orders,
  20 positions, 15.0% win rate, PnL −5,627.14 USDT. This strategy is
  profitable on the same dataset where mean-reversion lost, because it
  trades with the trend instead of against it, holds winners for hours
  instead of ~21 minutes, and pays far less in fees (1,962.67 vs 9,975.27)
  by trading less often with a tighter position cap.
- Why it works here: the average winner (+1,152.59) is larger than the
  average loser (−946.18) because the ATR trail lets trend legs run —
  average hold is 8 hours, against 21 minutes for the snap-back — and the
  trend filter kept entries to periods when the fast EMA was above the slow
  EMA. The two losers were cut by the slow-EMA stop rather than held
  through the decline, including the first trade (opened 2025-01-01 03:32
  UTC during the early dip, closed −1,514.08, the largest loser). The one
  open position at the end holds 0.88 BTC with +239.62 USDT of unrealized
  PnL; that is the only unrealized figure in the table.
  open position at the end holds 0.88 BTC with +239.62 USDT of unrealized
  PnL; that is the only unrealized figure in the table.

## Caveats

- The dataset is **synthetic and trends up ~14%** (about $50,248 →
  $57,363) over the 3.5 days, so trend-following entries look better on it
  than they would on flat or falling data. These figures say how the idea
  behaves on this sample, not how it would trade live. On a flat sample
  this strategy would trade less often and the trail would give back more
  of each leg before exiting.
- The sample catalog was generated, not downloaded: it is 5,000 synthetic
  minute bars, so anyone can regenerate the identical dataset (see below).
- One position is still open at the end of the run (0.88 BTC, +239.62 USDT
  unrealized). Total PnL is the comparable figure; the USDT cash balance
  alone understates the result because it excludes the BTC held.

## Reproduce the run

Engine commit `a0e400c`, .NET SDK 10.0.405, Ubuntu 24.04. From the
repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/draxster12-ema-pullback-rider/strategy.json --catalog ./catalog
```

Prepare the catalog (the same generated data used for the reported figures):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

Then run the configuration (paths in `backtest.json` are relative to the
repository root):

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/draxster12-ema-pullback-rider/backtest.json --output ./reports
```

The Engine writes `reports/draxster12-ema-pullback-rider/result.json`.
Rerunning reproduces the figures above exactly (verified: the same 35 orders,
10 positions, PnL +6,122.73 on three consecutive runs — twice from the build
workdir and once from the repository root using the deliverable `backtest.json`
against a freshly generated catalog).
