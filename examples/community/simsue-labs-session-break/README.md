# Session break (community strategy)

A close above the 40-bar high, taken only when price is above its 200-bar average and only inside the
London–New York window (Mon–Fri 07:00–16:00 UTC), managed with a 2 ATR stop, a 2.5R target and a
breakeven trail after 1.5R.

The window is the whole idea. A breakout that prints at 03:00 UTC is usually a liquidity wick; the same
close at 09:00 UTC is the market choosing a direction with volume behind it. The 200-bar average is
there to stop the strategy buying a breakout of a downtrend.

| File | What it is |
|---|---|
| `strategy.json` | the document (`schemaVersion` 2.0), 12 nodes |
| `backtest.json` | the run definition: 5000 one-minute bars of the synthetic `SIM/BTCUSDT` catalog |
| `result.json` | the engine's own output, unedited |

## Running it

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-session-break/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-session-break/backtest.json --output ./reports
```

CI that does exactly this, on the fork this PR comes from:
`simsue-labs/ext-f-audit` → run `49180365744` (build, catalog, validate, backtest, upload).

## Result

| | |
|---|---:|
| Bars | 5000 (2025-01-01 00:01 → 01-04 11:20 UTC) |
| Orders | 51 |
| Positions | 17 closed, 0 open |
| Win rate | 29.4% (5 winners, 12 losers) |
| Average winner / loser | +15.06 / −13.06 USDT |
| PnL | **−81.43 USDT** (−0.01% of 1,000,000) |
| Fees | 88.91 USDT |
| Profit factor | 0.48 |
| Expectancy | −4.79 USDT per trade |
| Max drawdown | 99.84 USDT (0.01%) |

## What the number actually says

**It loses, and almost all of the loss is fees.** Gross PnL is −81.43 + 88.91 = **+7.48 USDT**. On this
catalog the strategy is a scratch before costs: at 0.05 BTC per trade the round trip costs about 5.2
USDT, and 17 round trips is a bill of 88.91 against a gross seven-and-a-half. A 29.4% win rate is
enough for a 2.5R target (break-even needs 28.6%) but not enough to also pay 0.10% a side.

That is the honest reading, and it is the reason to publish the run rather than a tuned rerun: on a
synthetic random walk any parameter set is noise, so the useful output is the cost structure, not a
curve. Two things would change the verdict, and both are testable:

1. **Fees.** At 0.04% a side the same trades would have paid about 45 USDT instead of losing 81. The
   strategy needs a venue where a 2.5R target is not eaten by the round trip.
2. **A real tape.** The session filter has nothing to find in a catalog with no sessions. On real
   minute bars the window would cut far more than the 51% of bars it removes here, and the survivors
   are the ones with a direction.

## What is mine and what is not

The document is mine, written for this repository's catalog and CLI. The catalog is synthetic and comes
from `write-sample-catalog` (the README says so too); every number above is from `result.json` produced
by the run linked above, not from a hand calculation. AI assistance: the document and this write-up
were drafted with an AI assistant and checked by running them, not by trusting them.
