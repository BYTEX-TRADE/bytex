# Sweep and reclaim

A failed stop run as an entry. Price trades below a swing low that was already
confirmed as a pivot, then closes back above it on a bar whose lower wick is
most of its range. The break did not hold: the bar that reclaims the level is
where the sellers who ran the stops are out of the market, and the trade goes
long with the stop under the swept wick.

The document is `strategy.json` (Engine strategy document v2, no C#). It runs
unchanged in backtest, paper and live.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`, the sample instrument the repository's
  own example generator writes.
- Series: 1-minute last-trade bars, `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`.
- 15,000 bars, 2025-01-01 00:01 UTC to 2025-01-11 10:00 UTC.
- The bars are synthetic: `TestData.RandomWalkBars` in `examples/Bytex.Examples`,
  written by the repository's `write-sample-catalog` example. There is no seed
  argument; the walk is fixed in code, so the same command gives the same bars
  on any machine. **This is a random walk, not a market.** Every figure below is
  a statement about how the rules behave on that data, not evidence of an edge.

## Rules

Entry, all on the same closed bar (the document evaluates on bar close):

1. **Swept** - the bar's low is below the last confirmed swing low
   (`level.swing`, strength 5 bars each side).
2. **Reclaimed** - the bar's close is back above that same swing low.
3. **Rejection** - the bar is a bullish pin bar: lower wick at least 60% of its
   range, body at most 30% of it.
4. **Uptrend** - the close is above the 200-bar EMA, so the sweep is a pullback
   inside an uptrend rather than a breakdown in a downtrend.

Exit and risk:

- **Stop**: 1.5 ATR(14) below the low of the swept bar. Wide enough that the
  round trip's commission is a small part of one R; on this venue a 0.1% taker
  fee each way is charged against a stop that is typically a few tenths of a
  percent wide, so a tight stop is a stop that fees can reach on their own.
- **Breakeven**: once the trade is 1R in profit the stop moves to the entry.
- **Target**: 6R, which on this data is a cap rather than a plan. Most winners
  leave on the time stop below.
- **Time stop**: 120 bars.
- **Sizing**: risk 0.5% of the balance between entry and stop, capped at 50% of
  the free quote balance of notional per order.
- **Cooldown**: 30 bars after any close before the next entry, so one failed
  level is not bought three times in a row.
- One position at a time, long only (spot, cash account).

## Reproduce

From the repository root, on the engine commit this was run on
(`3019939dab7045b6fc9102ba1a93f1e6407f760e`), with .NET SDK 10.0.405:

```sh
# 1. A FRESH catalog directory. write-sample-catalog appends to a catalog that
#    already exists, so reusing one silently doubles the bar count and every
#    number below changes.
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-sweep 15000

# 2. The document validates with nothing to report.
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/daarrkkyy1261-svg-sweep-reclaim/strategy.json \
  --catalog ./catalog-sweep

# 3. The run. Paths in backtest.json are relative to the repository root.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/daarrkkyy1261-svg-sweep-reclaim/backtest.json
```

`result.json` here is the engine's own output from step 3, unedited. Two runs of
step 3 give the same figures to the cent.

## Results

SIM cash account, 1,000,000 USDT and 10 BTC at the start, simulated venue with
`bookDepth` and `partialFills`, 15,000 one-minute bars, 114 orders.

| | |
| --- | --- |
| Positions | 32 opened, 32 closed, 0 open (all long) |
| Win rate | 46.9% (15 winners, 17 losers) |
| Average winner / loser | +3,663.86 / -1,333.90 USDT (2.75 : 1) |
| Largest winner / loser | +5,942.37 / -2,682.91 USDT |
| Average hold | 1h 36m 32s |
| Ending balance | 1,032,281.53901079 USDT |
| Realised PnL | +32,281.53901079 USDT (+3.23%) |
| Commissions | 32,634.64977590 USDT |
| Max drawdown | 9,909.55114871 USDT (0.96%) |
| Profit factor | 2.42 |
| Sharpe / Sortino | 10.04 / 35.28 |
| Expectancy | 1,008.80 USDT per trade |

Exits: 15 by stop (-22,121.27 USDT in total), 17 by market order (+54,402.80),
which here means the 120-bar time stop - the 6R target was never reached.

**Read the commission line before the profit line.** Gross of commissions the
run made 64,916.19 USDT; commissions took 32,634.65 of it, so the net is half
the gross. The strategy trades one-minute bars on a random walk and pays 0.1%
taker on both sides; a design that holds longer per trade pays that fee fewer
times. The number worth taking from this run is the ratio, not the profit.

## What I tried and did not ship

Same catalog, same entry rules and sizing, three exits:

| Exit | Trades | Win rate | Net | Commissions | Max DD |
| --- | --- | --- | --- | --- | --- |
| 2.5R target, stop 2.0 ATR | 34 | 55.9% | +1.57% | 34,348.14 | 0.73% |
| 2.5R target, stop 1.5 ATR | 34 | 55.9% | +1.24% | 34,306.07 | 0.83% |
| 6R cap and 120-bar time stop, stop 1.5 ATR (shipped) | 32 | 46.9% | +3.23% | 32,634.65 | 0.96% |

The fixed-target versions win more often and make less. A 2.5R target is close
enough that a normal-sized win is mostly commission, and the trade that would
have paid for the losers is cut at 2.5R while it is still moving.

The first version of this strategy put the stop 0.25 ATR under the wick, with a
2R target and a 3-bar swing strength. On the same catalog it made 97 trades,
won 20.6% of them, and lost 7.69% net. Gross of commissions it made about
16,500 USDT; the commissions were 93,371.70. The stop was narrower than the
round-trip fee, so the fees, not the market, decided the outcome. That is the
one thing worth passing on to anyone building on this pattern: size the stop
against the cost of the round trip, not against the chart.
