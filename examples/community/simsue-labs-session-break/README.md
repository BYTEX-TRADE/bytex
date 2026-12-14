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

**It loses, and all of the loss is fees.** Gross PnL is −81.43 + 88.91 = **+7.48 USDT**. On this
catalog the strategy is a scratch before costs. At 0.05 BTC a trade the round trip costs about 5.2
USDT, and 17 round trips is a bill of 88.91 against a gross seven-and-a-half.

The arithmetic that follows is the useful part, and it is arithmetic, not another run:

| taker rate a side | fees on these 34 fills | PnL |
|---:|---:|---:|
| 0.11% (the venue rate this run used) | 88.91 | −81.43 |
| 0.04% | ≈ 32 | ≈ −25 |
| 0.01% | ≈ 8 | ≈ 0 |

Break-even sits near **0.01% a side**, which is below what any venue charges. A 29.4% win rate is
enough for a 2.5R target (28.6% is break-even *before* fees) and nothing else. So the honest verdict
is not "tune it and try again": this design needs a tape with real trends, where the winners are
larger than 2.5R and the win rate stays near 30%, or it needs the fee to be almost nothing.

I tried to run the 0.04% case rather than argue it — the fork's `fees` block on the document had no
effect (the run came back byte-identical at 88.91), so the engine takes fees from the venue, not from
the document. I removed that unrun variant instead of leaving a number in the table that no run
produced.

## What is mine and what is not

The document is mine, written for this repository's catalog and CLI. The catalog is synthetic and comes
from `write-sample-catalog` (the README says so too); every number above is from `result.json` produced
by the run linked above, not from a hand calculation. AI assistance: the document and this write-up
were drafted with an AI assistant and checked by running them, not by trusting them.
