# EMA cross with an ADX trend filter

A plain EMA cross trades every wiggle, and in a sideways market most of those
crosses are just noise paying fees. This strategy keeps the cross but adds one
question before entering: is there actually a trend here? ADX answers that.
If ADX is low, the cross is ignored, however clean it looks.

Long only, one position at a time, on 1-minute BTC/USDT bars (SIM venue in the
submitted backtest).

## Rules

- **Entry:** fast EMA (12) crosses above slow EMA (48) on a bar close, **and**
  ADX(14) is above 22 at that moment. Both must be true on the same bar.
- **Size:** 10% of the free USDT balance per trade, capped at 25% of balance.
- **Stop:** 2 × ATR(14) below the fill price, so the stop breathes with
  volatility instead of sitting at a fixed distance.
- **Target:** 2R (twice the entry-to-stop distance).
- **Trail:** once the trade is 1R in profit, the stop moves to breakeven.
- **Time stop:** the position is closed after 480 bars (8 hours) either way,
  so a trade that goes nowhere does not sit open forever.

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `fast` | 12 | Fast EMA period |
| `slow` | 48 | Slow EMA period |
| `adxPeriod` | 14 | ADX period |
| `adxMin` | 22 | Minimum ADX to take a cross |
| `atrMult` | 2 | Stop distance in ATR multiples |
| `sizePct` | 10 | Position size, % of free balance |

## Run it

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/su3274095935-gif-ema-adx-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/su3274095935-gif-ema-adx-trend/backtest.json --output ./reports
```

The backtest uses the deterministic sample catalog (seeded synthetic
1-minute BTC/USDT bars on the SIM venue, starting balances 1,000,000 USDT and
10 BTC). It is a plumbing and behaviour check, not evidence the idea makes
money on a real market — synthetic bars have no real trend structure to speak
of, and I would not trade this live without testing it on real archived data
first.

## Results

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`
Environment: Ubuntu 24.04.5 LTS x86_64 (cloud VM), .NET SDK 10.0.405
Document validation: `valid (0 warnings)`
Backtest period: 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z, 20,000 bars

| Figure | Value |
| --- | --- |
| Orders / fills | 98 / 195 |
| Closed positions | 32 (26 winners, 6 losers) |
| Win rate | 81.3% |
| Final USDT balance | 1,004,979.79 |
| Realized PnL (USDT) | +4,979.79 (+0.50%) |
| Fees (USDT) | 6,428.68 |
| Max drawdown (USDT) | 2,258.46 (0.22%) |

The full engine output is in `result.json` next to this file; the figures
above are copied from that run, and rerunning the commands above reproduces
them.

Read the profit with suspicion: the seeded sample series drifts strongly
upward over the window (fills start near 49,900 and end near 92,000), so a
long-only trend strategy is flattered by construction. Fees alone ate more
than the gross edge would suggest — 6,428.68 USDT of commissions against
4,979.79 USDT of net PnL. This run proves the document validates, trades,
and exits as designed; it does not prove the idea survives a real,
sideways, or falling market.

## Honest notes

- The ADX filter is the whole idea; without it this is the shipped EMA-cross
  example with different periods, which would not be an original entry.
- 22 is a round, conventional ADX threshold, not an optimized one. I did not
  sweep parameters against the sample data — tuning to synthetic bars would
  prove nothing.
- Fees matter a lot at 1-minute bars. If this were run on real data I would
  try 15-minute bars first.
