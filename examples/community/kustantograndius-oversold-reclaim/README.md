# Oversold reclaim reversion

A long-only mean-reversion strategy document for one-minute BTC/USDT bars. It does not buy weakness while it is still falling: it waits until the selling shows signs of stopping, then buys the snap back toward the mean — but only in a market that is ranging, not trending.

## Trading idea

Oversold readings alone catch falling knives. This strategy requires four things on the same bar before it buys:

1. **Reclaim** — RSI(14) crosses back above 30 (the `rsiReclaim` parameter). The cross is judged on the bar close, so a mid-bar spike that reverses never fires.
2. **Still discounted** — the close is below the Bollinger middle band (20-period SMA), so there is room to revert.
3. **Back inside the band** — the close is above the lower Bollinger band (20, 2σ). Price stretched outside the band and has already come back in; the strategy buys the reclaim, not the stretch.
4. **Ranging regime** — ADX(14) is below 25 (`adxMax`). In a strong downtrend, oversold stays oversold; the ADX filter keeps the strategy out of those tapes.

## Entry, exit, sizing, risk

- **Entry:** market buy when all four conditions hold; only while flat (`onlyWhenFlat`).
- **Target:** the Bollinger middle band as it stood when the position opened (`risk.exit` target unit `level`, fed by `bb:middle`).
- **Stop:** 2 × ATR(14) below the fill (`stopAtr`). The same distance (close − 2 ATR, computed by the `stopPrice` math node) feeds risk-percent sizing.
- **Trail:** after the trade is 1R in profit, the stop moves to breakeven.
- **Time stop:** 60 bars (`timeStop`). A reversion that has not happened in an hour of one-minute bars is closed rather than held.
- **Sizing:** risk 1% of the balance per trade (`riskPct`, mode `riskPercent`), capped at 25% of the free balance per order (`maxPercentOfBalance`) so a near stop cannot stake the account.

Parameters (`bbPeriod`, `bbK`, `rsiPeriod`, `rsiReclaim`, `adxMax`, `stopAtr`, `riskPct`, `timeStop`) are declared in `strategy.json` with ranges; the submitted run uses the defaults.

## Data

The submitted run uses the engine's own synthetic sample catalog — generated data, not market data — so any reviewer can reproduce it byte for byte without a subscription:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes the SIM BTC/USDT instrument and 20,000 one-minute bars from `TestData.RandomWalkBars` (seed 7, start price 50,000, drift `(u − 0.48) × price × 0.002` per bar, wicks up to 0.1% of price, volume 1–11). The instrument carries maker/taker fees of 0.001 (0.1%). Because the data is a seeded random walk, the figures below demonstrate the strategy's mechanics and risk behaviour; they are not evidence of an edge on real markets.

## Reproduce the run

From the repository root, at the engine commit named in `result.json`'s run (the PR head):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/kustantograndius-oversold-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/kustantograndius-oversold-reclaim/backtest.json --output ./reports
```

The backtest writes `reports/oversold-reclaim/result.json`; the submitted `result.json` is that file. Starting balances are 100,000 USDT and 1 BTC on the SIM cash venue; the data window is the full 20,000-bar catalog (2025-01-01T00:01Z onward, one-minute bars). No parameter overrides and no seed beyond the catalog generator's fixed seed 7.

## Reported figures (USDT)

FIGURES_PLACEHOLDER

Check them against `result.json`: `fills`, `positions`, the USDT `endingBalance`, `realizedPnl`, `commissions` and `maxDrawdown`. Re-running the commands above reproduces the same numbers, because the catalog is regenerated from the same seed and the engine is deterministic.

## Files

- `strategy.json` — version 2 strategy document (the strategy).
- `backtest.json` — runnable backtest configuration for the run above.
- `result.json` — the engine's JSON result from that configuration.
