# Round-number support bounce

A long-only JSON strategy document (Engine document format v2, no C#) that buys
rejections of round-number support on BTC/USDT.

## Idea

Round prices (every 1,000 USDT on BTC) attract resting limit orders and
stop clusters, so a dip that reaches one inside an uptrend often bounces.
This strategy only takes that bounce when the bar itself shows buyers stepping
in, and it refuses the trade when the dip is really a downtrend.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, long only)
- Input: 1-minute provider bars, evaluated on bar close

## Entry conditions (all must hold on the same bar)

1. The close is within **0.35% above** the nearest round number below it
   (`level.round` step 1000 + `ind.distance` percent).
2. The bar is a **bullish pin bar** (lower wick at least 55% of the range,
   body at most 35%): sellers pushed into the level and were rejected.
3. **RSI(14) below 45**: the entry is a dip, not a chase.
4. The close is **above EMA(100)**: the round level is support inside an
   uptrend, not a level being lost in a downtrend.
5. The **cooldown** is clear: no entry for 60 bars after a losing close.

## Exit and risk rules

- Market buy, sized by **risk percent**: 0.5% of balance risked to the stop,
  notional capped at 10% of balance. One position at a time (`onlyWhenFlat`).
- Stop anchored **under the round level**, offset by 1× ATR(14), so a wick
  through the level does not stop the trade out but a real break does.
- Target **1.5R**; after +1R the stop trails to **breakeven**.
- **Time stop** after 240 bars: a bounce that has not happened in four hours
  of 1-minute bars is not coming.
- Parameters (`roundStep`, `proximityPct`, `rsiCap`, `atrMult`, `riskPct`)
  are exposed in the document for sweeps.

## Reproduce the backtest

Engine commit: `0cc833d` (record the exact commit you run). Data is the
Engine's deterministic synthetic catalog: `TestData.RandomWalkBars`, seed 7,
start price 50,000 USDT, 20,000 one-minute bars. No subscription or external
data is needed; anyone with the repo can regenerate the identical catalog.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/kenziexbt0-dot-round-number-bounce/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/kenziexbt0-dot-round-number-bounce/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account with 100,000 USDT and no BTC.
Fees and fills are the simulated venue's defaults for the catalog instrument
(maker/taker 0.1% in the sample instrument definition); commissions are
reported in USDT in `result.json`.

## Reported result

Figures below are copied from the Engine's own summary of the run above
(20,000 synthetic 1-minute bars, starting balance 100,000 USDT).

- Run id / period: `round-number-bounce`, 2025-01-01T00:01Z to
  2025-01-14T21:20Z
- Orders / positions: 50 orders, 16 positions (15 closed, 1 still open at
  the end of the data)
- Win rate: 53.3% (8 winners, 7 losers), average duration 1h14m
- Final balances: 90,101.95 USDT + 0.106213 BTC (open position)
- PnL: +156.15 USDT (+0.16%); realized +117.05, unrealized +39.10
- Commissions: 310.75 USDT
- Maximum drawdown: 105.30 USDT (0.11%); Sharpe 4.58, profit factor 1.70

`result.json` in this directory is the Engine's own output from the
configuration above; rerunning the commands reproduces these figures.

## AI disclosure

Yes — AI tools helped draft this strategy document and README. The document
was validated and backtested by the author with the commands above, and the
submitted `result.json` is that run's unedited output.
