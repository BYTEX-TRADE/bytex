# Volume-confirmed body reclaim

A long-only Bytex version 2 strategy document for one-minute `SIM/BTCUSDT`
bars. It is a runnable research example, not a recommendation to trade.

## Idea

Strict bullish engulfing is awkward in a continuous crypto market: the next
bar normally opens at the previous close, so its body cannot extend strictly
below the previous down bar's body without a gap. This strategy tests the
continuous-market event underneath that pattern instead. After a short fall,
a down bar's open must be reclaimed by the next close, and that reclaim must
have both an expanded bar range and unusually high volume.

An entry requires all of these on the signal bar:

1. the previous bar closed below its open;
2. the current close is above the previous bar's open;
3. the 20-bar close slope is negative;
4. current volume has a 50-bar z-score above `0.5`;
5. current high minus low is greater than ATR(14); and
6. the 30-bar cooldown after a losing close is not active.

The strategy buys a fixed `0.1 BTC` at market, only while flat. Its stop is
`0.25 x ATR(14)` below the signal bar's low. The target is `1.5R`, where R is
the entry-to-stop distance. There is no trailing stop. A position is closed
after 90 bars if neither stop nor target has been reached.

## Reported run

- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Data: Bytex's deterministic synthetic random-walk generator, seed `7`
  (hard-coded in `TestData.RandomWalkBars`), starting price `50,000 USDT`,
  `20,000` one-minute bars
- Simulated window: `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z`
- Account: SIM cash account, `100,000 USDT`, no starting BTC
- Instrument fees: `0.1%` maker and `0.1%` taker, as defined by the sample
  instrument
- Fills: the Bytex simulated venue's bar-based fill model; no extra slippage
  or parameter overrides were configured
- Parameter overrides: none

Figures a reviewer can check in `result.json` (money in USDT):

| Figure | Result |
| --- | ---: |
| Iterations | 20,000 |
| Orders | 417 |
| Fills in the generated `fills.csv` | 278 |
| Closed positions | 139 |
| Open positions | 0 |
| Winners / losers | 51 / 88 |
| Win rate | 36.6906% |
| Starting balance | 100,000.000000 USDT |
| Ending balance | 97,936.900619 USDT |
| Net PnL | -2,063.099381 USDT (-2.063099%) |
| Commissions | 1,931.880381 USDT |
| Maximum drawdown | 2,092.135803 USDT (2.092091%) |
| Profit factor | 0.161194 |
| Expectancy | -14.842442 USDT per closed position |

This run lost money. The result is reported without tuning the parameters to
the sample. Commissions were larger than the net loss, which is the main
lesson of this one-minute test: at 0.1% per side, frequent small reversals
need a much larger edge than this signal showed on synthetic data. Synthetic
random-walk data also cannot establish that the idea works in a real market.

## Reproduce it

Run from the repository root at the commit above. Start with no existing
`catalog` directory, or move an old sample catalog aside first, so the data
is exactly the 20,000 bars described here.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/lembang78-volume-body-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/lembang78-volume-body-reclaim/backtest.json --output ./reports
```

The validator reported `valid (0 warnings)`; its instrument/data context
check was skipped because no catalog was passed to that command. The engine
writes `reports/lembang78-volume-body-reclaim/result.json`. This package was rerun on 2026-12-30 at the commit above with the
unchanged strategy and backtest configuration; the figures and
`result.json` are from that rerun.

## AI disclosure

AI was used to help design the document, run the local commands, and draft
this text. The strategy was actually validated and backtested locally, and
the losing result above is the engine output.
