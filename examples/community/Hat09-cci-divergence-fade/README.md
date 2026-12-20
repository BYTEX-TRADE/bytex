# CCI divergence fade — Hat09

Long-only exhaustion fade for BTC/USDT, submitted as a version 2 strategy
document (`strategy.json`). The idea is to buy a washed-out market only when
the turn is confirmed and the market is not already trending hard enough to
run the fade over.

## Market and timeframe

- Market: BTC/USDT (`bx-market:v2/SIM/BTCUSDT` in the submitted document, so
  the reproducible run needs no exchange account or credentials).
- Input: 1-minute last-price bars. The submitted backtest is the only
  timeframe validated; the parameters are bar counts, so retargeting the
  document to a slower series is a parameter change, not a code change.

## Entry

All of these must hold on the same bar close, and the strategy must be flat:

1. **Washout** — CCI(20) below −120.
2. **Confirmation** — bullish price/CCI divergence over 20 bars, **or** a
   bullish engulfing bar.
3. **Regime gate** — linear-regression R² over 50 bars below 0.35, i.e. no
   strong linear trend to fade into.
4. **Cooldown** — at least 240 bars since the last losing position closed.

## Exit and risk rules

- Market buy, sized by `riskPercent` at 0.25% of balance risked to the stop,
  with estimated notional capped at 5% of the free quote balance.
- Stop under the lowest low of the previous 40 bars (current bar excluded),
  buffered by 0.5 × ATR(14).
- Target at 2R; stop trails to breakeven after 1R.
- Time stop after 120 bars. One position at a time (`onlyWhenFlat`).

## Reproduce the run

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`
(Release BYTEX Engine 1.0.1), .NET SDK 10.0.405.

The data is the repository's own synthetic sample: seeded random-walk
1-minute bars (seed 7, start price 50,000, from
`examples/Bytex.Examples/TestData.cs`), generated locally — no market data is
redistributed and no subscription is needed. Starting balances are
1,000,000 USDT and 10 BTC on the SIM cash venue; fees and fills are the
simulated venue's defaults for that instrument.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/Hat09-cci-divergence-fade/catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Hat09-cci-divergence-fade/strategy.json --catalog examples/community/Hat09-cci-divergence-fade/catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Hat09-cci-divergence-fade/backtest.json --output examples/community/Hat09-cci-divergence-fade/reports
```

Validation result: `CCI divergence fade (Hat09): valid (0 warnings)`.

## Reported result (synthetic data — read this before the numbers)

`result.json` is the Engine result of the run above: 20,000 bars,
2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z. Figures a reviewer can check,
in USDT:

| Figure | Value |
| --- | ---: |
| Orders | 90 |
| Positions (closed / open) | 30 (30 / 0) |
| Win rate | 20.0% (6 winners, 24 losers) |
| Ending balance | 997,335.11156911 |
| Realized PnL | −2,664.88843089 (−0.27%) |
| Commissions | 2,997.41766263 |
| Max drawdown | 2,664.88843089 (0.27%) |
| Profit factor | 0.28 |

This is a **losing** result on synthetic random-walk data, and commissions
exceed the gross edge — the fade fires often enough that taker fees dominate.
It is reported as-is: the entry demonstrates a complete, validated,
reproducible document strategy with explicit risk rules, not a profitable
system. Do not trade it live on this evidence.

## AI disclosure

Yes — an AI assistant (Muse) helped author the strategy document, this
README, and the backtest run. The document was validated and the backtest was
executed locally; the figures above are the Engine's own output, not
hand-written.
