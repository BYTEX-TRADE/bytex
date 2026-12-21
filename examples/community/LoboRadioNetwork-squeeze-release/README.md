# Squeeze release with trend

A long-only volatility-compression strategy: it refuses to buy a breakout
unless the market was genuinely coiled first, and it gives every trade a
defined stop, target, and deadline.

**Read the honesty note before the numbers.** The backtest runs on the
engine's deterministic synthetic catalog, and that data has a strong built-in
upward drift — price goes from 50,000 to about 94,600 USDT over the run. Almost
any long-only strategy that stays in the market will show a profit on it. The
figures below prove the document validates, trades, manages risk, and
reproduces exactly. They do not prove an edge, and I haven't tuned parameters
to pretend otherwise.

## The idea

Bollinger Bands measure volatility through the standard deviation of price. A
Keltner Channel measures it through average true range. When the Bollinger
Bands sit entirely inside the Keltner Channel, recent closes have been quieter
than the bar-to-bar range would suggest — the market is compressing. Traders
call this a squeeze, and the useful moment isn't the squeeze itself but its
release: the first close that pushes out of the bands after a real period of
compression.

Two things keep that from becoming a coin flip. First, the strategy only arms
itself after the squeeze has held for several consecutive bars, so a one-bar
accident doesn't count. Second, the release has to agree with the larger
picture — hourly momentum positive and price above a four-hour trend average —
because buying upside releases inside a downtrend is how squeeze systems bleed.

This differs from the shipped examples in what drives the entry. Nothing here
keys off a price range, a support level, or a moving-average cross. The trigger
is a change in the volatility regime, and the latch that remembers "we were
squeezed" is the heart of the document.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT`, cash account, quote currency USDT
- Candles: 1-minute provider bars, last price, evaluated on the bar close
- The bands use the textbook 20-bar period. That isn't laziness: a squeeze
  only exists when 2σ of closes can fit inside 1.5×ATR, and stretching the
  band period without rescaling the Keltner multiplier makes the condition
  nearly impossible. Longer horizons enter through the momentum and trend
  filters instead, where they belong.

## Entry

All of these must be true on the same bar close:

1. **Armed.** The upper Bollinger Band (20, 2σ) was below the upper Keltner
   Channel (20, 1.5×ATR(10)) and the lower band was above the lower channel
   for at least 6 consecutive bars, which sets a latch. A close below the
   lower Bollinger Band disarms it — the compression resolved downward, so
   the setup is dead — and holding a position disarms it too, so every trade
   needs a fresh squeeze.
2. **Release.** The close crosses above the upper Bollinger Band, confirmed
   on the bar close.
3. **Momentum.** 60-bar rate of change is above zero.
4. **Trend.** The close is above the 240-bar EMA.
5. **Cooldown.** At least 60 bars have passed since the last position closed,
   winner or loser.

## Exit, sizing, and risk

- **Size:** 10% of the free balance per trade, one position at a time
  (`onlyWhenFlat`), long only, market orders.
- **Stop:** 1.2% below the fill price. On minute bars an ATR stop would sit
  only a few bar-ranges away and the 0.1%-per-side fees would dominate every
  trade; a percent stop sized to the holding horizon keeps round-trip fees
  near a sixth of the risk instead of most of it. A full stop-out costs about
  0.12% of the account.
- **Target:** 2R, where R is the entry-to-stop distance.
- **Trail:** once a trade is 1R in profit, the stop moves to breakeven and
  never loosens.
- **Time stop:** 360 bars (six hours). A squeeze release that hasn't paid in
  six hours wasn't the move it promised to be.
- **Cooldown:** 60 bars after any close, which also forces the next entry to
  wait for a new squeeze rather than chasing the same move.

## Reproducing the run

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d` (BYTEX Engine
1.0.1), .NET 10. From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/LoboRadioNetwork-squeeze-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/LoboRadioNetwork-squeeze-release/backtest.json --output ./reports
```

The data is generated, not downloaded, so there's nothing to redistribute.
`TestData.RandomWalkBars` uses `System.Random` with seed 7, a start price of
50,000, and a start time of 2025-01-01T00:00Z; the 20,000 minute bars run to
2025-01-14T21:20Z. The drift term is `(U − 0.48) × 0.2%` per bar, which is
where the upward bias comes from — the mean isn't zero.

`backtest.json` starts the SIM cash account with 100,000 USDT and no BTC, so
the ending balance is the whole story. Fees come from the sample instrument
itself (0.1% maker, 0.1% taker), the simulator applies partial fills with a
10% bar-volume share, and `closePositionsAtEnd` is on so no position is left
open to flatter or hurt the result. There are no parameter overrides in the
submitted configuration; the defaults in `strategy.json` are what ran.

Validation printed `Squeeze release with trend: valid (0 warnings)`. I ran
the backtest twice and compared the two `result.json` files field by field:
identical apart from the wall-clock fields (`runStarted`, `runFinished`,
`elapsedSeconds`).

## Figures you can check

All amounts in USDT, from the submitted `result.json`:

| Figure | Value |
| --- | --- |
| Starting balance | 100,000.00 |
| Ending balance | 103,670.04 |
| Total PnL (all realized) | +3,670.04 (+3.67%) |
| Commissions paid | 962.66 |
| Positions | 47, all long, all closed |
| Orders / fills | 171 / 98 (partial fills, so fills exceed two per trade) |
| Winners / losers | 37 / 10, win rate 78.7% |
| Average winner / loser | +128.45 / −108.26 |
| Largest winner / loser | +226.91 / −144.94 |
| Max drawdown | 283.73 (0.28%) |
| Profit factor | 4.39 |
| Average duration | 5h 11m |

Exit reasons tell the more honest story: 29 trades left on the time stop, 10
hit the 2R target, 7 hit the stop, and 1 was closed at the end of the run.
The strategy spent about 73% of all bars in the market. On data that rises
89% in two weeks, being long most of the time with bounded losses explains
the result without needing any skill from the entry signal.

## Is it knife-edge?

I picked the parameters from convention and from the fee arithmetic above,
then ran one neighborhood pass — each row changes a single parameter through
`parameterOverrides` and leaves the rest at the submitted defaults. I didn't
search beyond this, and the submitted values aren't the best row in the table,
which is the point.

| Change | Trades | Win rate | PnL (USDT) | Max DD |
| --- | --- | --- | --- | --- |
| Submitted defaults | 47 | 78.7% | +3,670.04 | 0.28% |
| Band period 16 | 46 | 76.1% | +3,599.71 | 0.33% |
| Band period 25 | 45 | 82.2% | +3,849.68 | 0.28% |
| Squeeze held 4 bars | 47 | 78.7% | +3,700.85 | 0.28% |
| Squeeze held 10 bars | 46 | 80.4% | +3,688.95 | 0.26% |
| Stop 0.9% | 51 | 74.5% | +3,773.06 | 0.26% |
| Stop 1.5% | 45 | 82.2% | +4,215.45 | 0.29% |
| Trend EMA 180 | 47 | 78.7% | +3,725.61 | 0.26% |
| Trend EMA 300 | 47 | 78.7% | +3,670.04 | 0.28% |
| Trend EMA 60 (weak filter) | 47 | 76.6% | +3,476.49 | 0.31% |
| Target 1.5R | 49 | 81.6% | +4,060.06 | 0.30% |
| Target 3R | 44 | 75.0% | +4,264.93 | 0.30% |

Nothing collapses or explodes when a parameter moves, and the trade count
stays in the mid-40s. That's evidence the behavior isn't an artifact of one
lucky setting. It isn't evidence the strategy would make money on a real
market, because every row shares the same drifting data.

## Limitations

- **Synthetic, drifting, single-path data.** One seed, one instrument, two
  weeks, and a built-in upward mean. A real evaluation needs archived BTCUSDT
  bars across up, down, and sideways regimes, plus a buy-and-hold comparison
  on the same window — here buy-and-hold would have made far more, since the
  strategy only ever risks 10% of the balance.
- **Long only.** In a sustained downtrend the trend filter should keep it
  mostly flat, but "mostly" hasn't been tested on data that actually falls.
- **The latch has no expiry.** Once armed, it stays armed until price breaks
  the lower band or a position opens. A squeeze from hours ago can still
  authorize a breakout. An expiry window is the first improvement I'd make.
- **Minute bars with a six-hour horizon** means many evaluations for a slow
  decision. Aggregated candles would be cleaner if the catalog carried them.
- **No volume confirmation.** The sample catalog's volume is independent
  noise, so a volume filter would only look principled while testing nothing.
  On real data, an OBV or volume-expansion check on the release bar would be
  worth adding.
- Sharpe and Sortino in `result.json` (16.1 and 95.4) are artifacts of smooth
  synthetic equity on minute bars. Don't quote them.

## AI disclosure

This entry was drafted with AI assistance. The strategy document, backtest
configuration, and this README were written by an AI agent working from the
engine's node catalog and documentation, not hand-coded by a human. Every
number here comes from actually running the engine at the commit above — the
validator, the submitted backtest, a reproducibility rerun, and the
neighborhood pass — rather than from estimates.
