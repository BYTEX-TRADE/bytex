# RSI snap-back with trend filter

A textbook long-only mean-reversion strategy as a Bytex strategy document
(JSON, no C#). It uses only classic, published ideas — nothing proprietary —
and layers three independent confirmations plus account-level risk limits on
top of the basic oversold-recovery entry.

## Idea

Dip-buying only works when the dip is a pullback inside an uptrend, not the
start of a downtrend. The strategy therefore requires all of:

1. **Oversold first.** RSI(14) has traded below 30. A latch (`flow.latch`)
   remembers that this happened; the setup expires if RSI runs above 55
   before an entry.
2. **Recovery, not falling knife.** Entry fires on the first bar where RSI
   is back above 30 — the stretch has started to unwind.
3. **Trend filter.** Price must still be above its 100-bar EMA, so the dip
   is a pullback in an uptrend rather than a falling market.
4. **Directional confirmation.** ADX(14) directional indicators must agree
   the trend points up (`+DI > -DI`), so entries are skipped while the
   dominant directional movement is still down.
5. **Daily loss limit.** Once the day's realised loss reaches 1% of the
   balance, no new entries for the rest of the UTC day (`risk.dailyLoss`).

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (the sample catalog instrument; retarget by
  editing the one `instruments` entry).
- Bars: 1-minute, last price, provider source — matches the sample catalog
  written by `write-sample-catalog`.

## Entry, exit and risk rules

- **Entry:** market buy when the latch is armed, RSI > 30, close > EMA(100),
  `+DI > -DI`, the daily-loss limit is clear, and the cooldown is clear.
  One position at a time (`onlyWhenFlat`, plus entry/manage phases).
- **Size:** 10% of balance per trade (`percentOfBalance`).
- **Stop:** 1.5 × ATR(14) below the fill (`risk.exit`, entry anchor).
- **Target:** 2R (twice the entry-to-stop distance).
- **Trailing stop:** once the trade is +1R in profit, the stop trails
  1 × ATR behind the bar close and never loosens.
- **Time stop:** 240 bars.
- **Cooldown:** no new entry for 60 bars after a losing close.
- **Daily loss limit:** entries blocked after 1% of balance realised loss
  in a UTC day.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `rsiPeriod` | 14 | RSI lookback |
| `oversold` | 30 | Oversold RSI level (arm below, enter on recovery above) |
| `trendPeriod` | 100 | Trend EMA period |
| `atrMult` | 1.5 | Stop distance in ATR(14) multiples |
| `sizePct` | 10 | Position size, % of balance |
| `dailyLossPct` | 1 | Daily realised-loss limit, % of balance |

Fixed textbook constants in the document: ADX period 14, setup expiry at
RSI 55, target 2R, trailing stop arms at +1R and trails 1 ATR, time stop
240 bars, cooldown 60 bars. All values are round, published defaults —
none were tuned against the sample data below.

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
# 1. Deterministic synthetic catalog (20,000 one-minute bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate the document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/something123cool-rsi-snapback-trend-filter/strategy.json \
  --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/something123cool-rsi-snapback-trend-filter/backtest.json \
  --output ./reports
```

Starting balances are 1,000,000 USDT and 10 BTC on the SIM cash venue; fees
and fills are the simulated venue defaults. The engine writes
`reports/<run-id>/result.json`; the submitted `result.json` is that file
from the run below, and rerunning the commands above should reproduce its
figures exactly (the sample catalog is deterministic).

## Result

Engine run on 2026-12-25 (Ubuntu 24.04.5 LTS x86_64, .NET SDK 10.0.405,
repository commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`), using exactly
the commands above. `documents validate` reported:
`RSI snap-back with trend filter: valid (0 warnings)`.

Backtest summary, verbatim from the engine:

```
Backtest rsi-snapback-trend-filter (BACKTESTER-001)
  Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-14T21:20:00.0000000Z
  Iterations:  20000 in 2.509s
  Orders:      27   Positions: 9 (closed 9, open 0)
  Win rate:    44.4 %   Winners: 4   Losers: 5   Avg duration: 00:17:20
  [USDT] start 1,000,000.00  end 998,957.70729843  pnl -1,042.29270157 (-0.10%)  realized -1,042.29270157  unrealized 0.00  fees 1,799.66520892
           max drawdown 1,181.48240236 (0.12%)  sharpe -7.25  sortino -7.05  profit factor 0.28  expectancy -115.81
  [BTC] start 10.00  end 10.00  pnl 0.00 (0.00%)  realized 0.00  unrealized 0.00  fees 0.00
           max drawdown 0.00 (0.00%)  sharpe 0.00  sortino 0.00  profit factor 0.00  expectancy 0.00
```

The committed `result.json` is the engine's own output file from this run.
As expected on synthetic random-walk data, the strategy loses to fees
(1,799.67 USDT of fees against a -1,042.29 USDT result); parameters were
not tuned against this data.

## Notes and limits

- This is a teaching example of a classic setup, not a claim of edge. On
  random-walk-like data it loses to fees, like most mean-reversion rules;
  the point is a clean, checkable document that exercises the latch,
  compare, ADX directional filter, daily-loss limit, cooldown and
  ATR-exit-with-trailing nodes together.
- The sample is synthetic and short (20,000 one-minute bars, 9 closed
  positions) — far too little to judge the idea either way, and no
  parameter was selected by looking at these numbers.
- Long only, spot-style sizing; no shorting, no leverage.
- Drafted with AI assistance, as the hackathon rules allow; the document
  was validated and backtested as described above and the numbers are real
  output from my machine.
