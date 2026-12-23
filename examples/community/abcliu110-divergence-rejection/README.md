# Divergence rejection (abcliu110)

A long-only reversal strategy for the Bytex engine, submitted as a version 2 strategy document (`strategy.json`) for the DoraHacks community strategy track.

## Idea

A bullish RSI divergence says that selling pressure is fading: price prints a lower low while RSI prints a higher low. On its own, a divergence is an early warning, not a trigger, because price can keep falling. This strategy therefore waits for the market to *confirm* the divergence with a bullish rejection candle on the same bar, either a bullish pin bar (long lower wick, small body) or a bullish engulfing bar. Only when the divergence and the rejection appear together does it buy.

It is not a parameter change of a shipped example: the shipped document examples (`ema-cross`, `breakout-retest`, `support-bounce`) use EMA crosses, range breakouts and support holds. None of them uses the `cond.pattern.*` nodes.

- **Market / input:** SIM BTCUSDT, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Entry (all must hold on the same bar close, and the strategy must be flat):**
  1. `cond.pattern.divergence` (bullish, lookback 20) between the bar close and RSI(14).
  2. A bullish rejection candle: `cond.pattern.pinBar` (bullish, defaults wick/range >= 0.66, body/range <= 0.30) **or** `cond.pattern.engulfing` (bullish).
  3. `risk.dailyLoss` is still OK: the UTC day's realized loss is below 2% of the free balance.
  4. `risk.cooldown` is still OK: at least 30 bars have passed since the last losing position closed.
- **Exit:** `risk.exit` places a protective stop at `close - 1.5 x ATR(14)` (the close of the signal bar) and a take-profit at 2R. After the trade reaches 1R, the stop trails to breakeven. Every position in the submitted run ended at its stop or its target.

## Risk rules

| Rule | Node | Setting |
| --- | --- | --- |
| Position size | `risk.sizing`, `riskPercent` | 0.5% of balance at risk between entry and the stop level, capped at 20% of balance notional |
| Stop loss | `risk.exit` | signal close minus 1.5 x ATR(14) |
| Take profit | `risk.exit` | 2R |
| Breakeven trail | `risk.exit` | move stop to breakeven after 1R |
| Daily loss limit | `risk.dailyLoss` | stop new entries once the UTC day has realized a 2% loss |
| Cooldown | `risk.cooldown` | no new entry for 30 bars after a losing close |
| One position at a time | `act.order` | `onlyWhenFlat: true` |

## Node graph

```
bars ─┬─> rsi(14) ─> divergence(bullish, 20) ─┐
      ├─> pinBar(bullish) ─┐                  ├─> signal (all) ─┐
      ├─> engulfing(bull.) ┴─> rejection (any)┘                 │
      ├─> atr(14) ─> atr x 1.5 ─> stopLevel = close - 1.5 ATR ──┼─> risk.sizing (0.5%) ─> buy (market) ─> risk.exit
      │                                                          │
      └─ close                                                   ├─ dailyLoss ok ─┘
                                                                 └─ cooldown ok ─┘
phases: entry --buy:filled--> manage --protect:closed--> entry (repeat)
```

Parameters (defaults in `strategy.json`): `divLookback` 20, `stopAtrMult` 1.5, `targetR` 2, `riskPct` 0.5, `dailyLossPct` 2, `cooldownBars` 30.

## Data

The run uses the engine's deterministic sample catalog: SIM BTCUSDT, 20,000 one-minute bars of the seeded random walk (seed 7, start price 50,000), from 2025-01-01T00:01Z to 2025-01-14T21:20Z. It is generated locally, needs no download and no subscription.

- Engine: BYTEX Engine 1.0.1, commit `9a6856b11a0cf7aad80eb03e0866953200437563`, .NET SDK 10.0.405, Debian 13 x64.
- Generator: `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`
- SHA-256 of the generated bar data (`catalog/bars/.../segments/*.parquet`): `360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93` (the segment file name is random per generation; the content hash was identical across two generations).
- SHA-256 of the instrument file (`catalog/instruments/bx-market%3Av2%2FSIM%2FBTCUSDT.json`): `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`
- Account: SIM cash, starting balances 1,000,000 USDT and 10 BTC. Fees and fills are the engine defaults (simulation reports `bookDepth` and `partialFills`, bar volume share 0.1), so market orders fill in slices across bars.

## Reproduce

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/abcliu110-divergence-rejection/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/abcliu110-divergence-rejection/backtest.json --output ./reports
```

Validation printed `Divergence rejection: valid (0 warnings)`. The engine writes `reports/abcliu110-divergence-rejection/result.json`; `result.json` in this directory is that file from the run described here. Running the backtest twice produced results that are identical apart from the wall-clock fields `runStarted`, `runFinished` and `elapsedSeconds`.

## Result

All figures are in USDT unless noted.

| Figure | Value |
| --- | ---: |
| Iterations (bars) | 20,000 |
| Orders | 45 (15 market entries, 15 stop-market, 15 limit targets) |
| Fills | 185 |
| Positions | 15 (15 closed, 0 open), all long |
| Exit reasons | 9 stop, 6 target |
| Winners / losers | 6 / 9 (win rate 40.0%) |
| Starting balance | 1,000,000.00 |
| Ending balance | 998,059.7995912 |
| Realized P&L | -1,940.2004088 (-0.19%) |
| Commissions | 5,999.23527219 |
| Max drawdown | 3,097.3522033 (0.31%) |
| Profit factor | 0.57 |
| Average winner / loser | 425.18 / -499.03 |
| Largest winner / loser | 587.35 / -859.59 |
| Sharpe / Sortino | -4.65 / -5.41 |

Figures a reviewer can check quickly: 15 closed positions, ending USDT balance 998,059.7995912, realized P&L -1,940.2004088 USDT, max drawdown 3,097.3522033 USDT.

**Honest reading:** on this synthetic random walk the strategy loses a small amount, and commissions (about 6,000 USDT) are larger than the net loss. The random walk has no persistent structure for a divergence to exploit, so this run shows that the rules execute, size and exit as described and reproduce exactly; it is not evidence of profitability. The risk controls kept the loss and drawdown small relative to the account.

## AI disclosure

AI tools assisted in designing the document, running the commands and writing this README. All commands were run locally and the outputs above are from those runs.
