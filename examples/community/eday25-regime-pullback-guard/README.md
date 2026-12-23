# Regime pullback guard (eday25)

A long-only strategy document (JSON, schema 2.0) that only buys pullbacks
inside a confirmed uptrend, sizes every trade by the distance to its ATR stop,
and stops trading for the day after a bounded loss. It is built to lose small
and rarely, not to squeeze a particular dataset: every parameter is a round
number chosen before the reported run, and the sensitivity table below is
published exactly as measured, including the variants that lose money.

## Market and timeframe

- Instrument in the document: `bx-market:v2/SIM/BTCUSDT` (retarget the single
  `instruments` entry to run it elsewhere).
- Input: 1-minute bars (`main` candle series), evaluated on bar close.
- Direction: long only, one position at a time, flat before every entry.

## Entry conditions (all must hold on the same bar close)

Regime — the market must already be trending up:

1. Close above the 200-bar EMA (`trendPeriod`).
2. That EMA rising: its 20-bar percent slope is above zero.
3. ADX(14) at or above 18 (`adxMin`) — a trend exists, not just a drift.
4. +DI above −DI — the trend that exists points up.

Trigger — the pullback must be over:

5. RSI(14) crosses back up through 45 (`rsiTrigger`) after dipping below it.

Guards — risk state must allow a new trade:

6. The day's realised loss is under 2% of balance (`dailyLossPct`,
   `risk.dailyLoss`); past that, no new entries until the next UTC day.
7. At least 30 bars since the last losing position closed
   (`risk.cooldown`), so a failing regime cannot be re-entered bar after bar.
8. No position already open (`risk.maxPositions` = 1).

## Position sizing and exits

- Size: `riskPercent` — a stop-out costs 0.5% of the balance (`riskPct`),
  computed against the actual stop price (close − 2×ATR(14), `atrMult`),
  with a hard ceiling of 20% of balance in one position so a very quiet
  market cannot turn "0.5% risk" into an oversized position.
- Stop: the same close − 2×ATR price, placed as a resting order by
  `risk.exit` when the position opens. There is no entry without this stop.
- Target: 2.5R (2.5× the entry-to-stop distance).
- Trail: after +1R, the stop trails 1.5×ATR behind the close and never
  loosens.
- Time stop: the position is closed after 720 bars (12 hours of 1-minute
  bars) whatever it is doing, so a dead trade cannot sit open indefinitely.

## Reproduce the reported run

Engine commit: `a0e400c` ("Hackathon (#2)"), .NET SDK 10.0.405.

The reported figures come from the repository's own deterministic synthetic
catalog — the same generator the quick start uses — so anyone can reproduce
them byte-for-byte without a data subscription. This is a mechanics and
risk-behaviour demonstration, **not** evidence the strategy makes money on a
real market: the generator is a seeded random walk with a slight upward
drift, and a trend-following rule is expected to look flattered on it.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/eday25-regime-pullback-guard/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/eday25-regime-pullback-guard/backtest.json \
  --output ./reports
```

`write-sample-catalog` writes the SIM BTCUSDT instrument and 20,000 seeded
(seed 7) 1-minute bars starting 2025-01-01, start price 50,000. The backtest
config starts with 100,000 USDT and 0 BTC, no parameter overrides, and the
engine's default simulated-venue fee/fill model. The validator reports
`valid (0 warnings)`.

### Reported figures (check these in `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Ending balance | 100,396.26 USDT (start 100,000 USDT) |
| Total PnL | +396.26 USDT (+0.40%), all realised |
| Commissions | 1,604.77 USDT |
| Max drawdown | 549.39 USDT (0.55%) |
| Sharpe / Sortino | 2.85 / 4.56 |
| Profit factor | 1.36 |
| Positions | 40 closed, 0 open; 23 winners, 17 losers (57.5% win rate) |
| Largest winner / loser | +122.84 / −100.63 USDT |
| Average duration | 50 minutes |

Note the commissions are about 4× the net PnL: on 1-minute bars the fee model
is the strategy's biggest opponent, which is itself a finding worth knowing
before pointing this at a live venue.

## Parameter sensitivity (anti-overfit check)

One parameter changed at a time from the submitted defaults, same catalog and
config, via `parameterOverrides`. The submitted defaults were **not** moved to
the best row — that would be fitting the seed, not the market.

| Variant | PnL (USDT) | Sharpe | Max DD | Trades | Win rate | Fees (USDT) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **Submitted defaults** | **+396.26** | **2.85** | **0.55%** | **40** | **57.5%** | **1,604.77** |
| trendPeriod 100 | +398.06 | 3.17 | 0.45% | 39 | 56.4% | 1,565.33 |
| trendPeriod 300 | +45.00 | 0.31 | 0.65% | 46 | 54.3% | 1,840.49 |
| atrMult 1.5 | −607.70 | −6.77 | 0.79% | 41 | 39.0% | 1,638.24 |
| atrMult 2.5 | +1,068.76 | 7.32 | 0.31% | 38 | 81.6% | 1,530.71 |
| rsiTrigger 40 | −25.83 | −5.92 | 0.15% | 4 | 25.0% | 160.17 |
| rsiTrigger 50 | −2,009.45 | −12.98 | 2.16% | 100 | 39.0% | 3,968.09 |
| adxMin 25 | +743.72 | 8.83 | 0.20% | 15 | 73.3% | 602.91 |

Reading it honestly: the result is fragile. A tighter ATR stop (1.5) or a
higher RSI trigger (50, which trades far too often and pays for it in fees)
both lose money on this data, and the two "better" rows (atrMult 2.5,
adxMin 25) are exactly the kind of improvement a single seeded dataset
cannot be trusted to confirm. What does hold across every row is the risk
shape: max drawdown stays between 0.15% and 2.16% and no single loss exceeds
about 0.1% of the starting balance, which is the behaviour the guards were
built for. Anyone taking this further should re-run it on archived real bars
(the config only needs a different catalog) and on a walk-forward split
before believing any of the PnL figures, including the submitted one.

## Files

- `strategy.json` — the strategy document (version 2 format).
- `backtest.json` — the runnable backtest configuration used above; paths are
  relative to the repository root.
- `result.json` — the engine's JSON result from that exact run.
