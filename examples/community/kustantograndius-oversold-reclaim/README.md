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
- **Target:** twice the risk (`risk.exit` target unit `r`, value 2) — the reversion is allowed to overshoot the middle band instead of being capped at it.
- **Stop:** 2 × ATR(14) below the fill (`stopAtr`). The same distance (close − 2 ATR, computed by the `stopPrice` math node) feeds risk-percent sizing.
- **Trail:** after the trade is 1R in profit, the stop trails 2 ATR behind the bar close (and never loosens), so a winner that keeps reverting is followed rather than scratched at breakeven.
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

From `result.json` as committed in this PR (20,000 one-minute bars, SIM BTC/USDT, run id `oversold-reclaim`):

| Figure | Value |
| --- | --- |
| Orders | 100 |
| Positions (winning / losing) | 31 (7 / 24), none left open |
| Win rate | 22.58% |
| Ending balance | 98,270.19 USDT and 1.000 BTC |
| Net return | −1,729.81 USDT (−1.73%) |
| Commissions | 1,533.98 USDT |
| Maximum drawdown | 1,761.35 USDT (1.761%) |
| Profit factor | 0.226 |
| Expectancy | −55.80 USDT per trade |
| Average winner / loser | 71.97 / −93.07 USDT |
| Largest winner / loser | 110.16 / −127.25 USDT |
| Average holding time | 2,067 seconds (≈34 bars) |

Read these numbers for what they are. The catalog is a seeded random walk: by construction it has no mean-reversion edge to harvest, and its one-minute ATR is the same order of magnitude as the 0.1% taker fee charged on every fill. Commissions account for 1,533.98 of the 1,729.81 net loss; before fees the run is −195.83, which is what a no-edge tape should produce. What the run does demonstrate is the risk behaviour the document promises: 31 entries, all in ranging oversold conditions, every position closed mechanically by target, trail, stop or time stop, the worst single trade −127.25 (0.13% of starting equity) and maximum drawdown 1.76% while risking 1% per trade. The 2R target is what lifts the average winner to 71.97; capping exits at the middle band instead scratched winners at a fraction of that in testing. On real ranging data the same rules are the hypothesis; this run proves the document executes, sizes, stops and reports exactly as described.

Check the figures against `result.json`: `totalOrders`, `totalPositions`, `trades.winners` / `trades.losers` / `trades.winRate`, and the USDT entry of `currencies` (`endingBalance`, `realizedPnl`, `totalCommissions`, `maxDrawdown`, `profitFactor`, `expectancy`). Re-running the commands above reproduces the same numbers, because the catalog is regenerated from the same seed and the engine is deterministic.

## Files

- `strategy.json` — version 2 strategy document (the strategy).
- `backtest.json` — runnable backtest configuration for the run above.
- `result.json` — the engine's JSON result from that configuration.
