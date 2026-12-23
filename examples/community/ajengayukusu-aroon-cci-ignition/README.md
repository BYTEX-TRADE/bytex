# Aroon CCI ignition

Long-only trend ignition on one-minute bars. Aroon answers "how fresh is the trend" and CCI answers "has momentum actually turned". Either one alone fires too often: Aroon stays pinned through a whole move, and CCI crosses zero inside ranges. Requiring the CCI zero cross to happen while the Aroon oscillator is already above 50 means the entry only happens when a fresh uptrend and a momentum turn agree on the same bar.

## Rules

- Market and input: `bx-market:v2/SIM/BTCUSDT`, one-minute provider candles, evaluated at bar close.
- Entry: CCI(20) crosses above 0 on the bar close, Aroon oscillator(25) is above 50, and the cooldown gate is open. One position at a time, only when flat.
- Sizing: risk 1 percent of the balance against the stop distance, capped at 25 percent of the balance in one position.
- Stop: entry minus 2 times ATR(14). The same stop price feeds the sizing node, so the risk percent is measured against the real stop.
- Target: 3R. After 1R the stop trails to breakeven.
- Time stop: 240 bars.
- Cooldown: 30 bars after a losing position closes before the next entry.

Parameters are document parameters (`aroonPeriod`, `cciPeriod`, `aroonFloor`, `atrMult`, `riskPct`), so a sweep can vary them without editing the graph.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. The dataset is the engine's synthetic sample catalog, generated locally, no download and no subscription:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ajengayukusu-aroon-cci-ignition/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ajengayukusu-aroon-cci-ignition/backtest.json --output ./reports
```

The validator reports the document valid with 0 warnings. The backtest writes `reports/ajengayukusu-aroon-cci-ignition/result.json`; the copy submitted here as `result.json` is from that run, and rerunning the same commands reproduced the same figures.

## Reported figures

Window 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z, 5000 one-minute bars, starting balances 1000000 USDT and 10 BTC, cash account, OHLC path bar execution, engine default fees.

- Orders: 76. Positions: 16, all closed, 13 winners and 3 losers, win rate 81.3 percent.
- USDT: start 1000000.00, end 1013632.78, PnL +13632.78 (+1.36 percent), fees 8064.22 USDT.
- Max drawdown: 3510.58 USDT (0.35 percent). Profit factor 5.01, expectancy 852.05 USDT per position.
- BTC balance unchanged at 10.00.

These are synthetic-data figures. They prove the document runs, trades, sizes by risk, and exits by its own rules; they are not a claim about live markets.

AI disclosure: I use AI tools, and I ran and verified everything here myself before submitting.

## Robustness check

The shipped parameters were not tuned on this dataset. As a check that the idea is not a single lucky parameter set, each parameter was varied one at a time through `parameterOverrides` on the same catalog and window. Every variant stayed profitable on this synthetic data:

| Variant | Positions | USDT PnL |
| --- | --- | --- |
| Shipped (Aroon 25, CCI 20, floor 50, stop 2 ATR) | 16 | +13632.78 |
| Aroon period 14 | 15 | +2398.25 |
| Aroon period 50 | 19 | +11807.31 |
| CCI period 14 | 18 | +15335.19 |
| Aroon floor 30 | 20 | +9934.45 |
| Aroon floor 70 | 8 | +11509.30 |
| Stop 1.5 ATR | 19 | +11616.74 |
| Stop 3 ATR | 14 | +16774.48 |

Reproduce any row by adding the matching `parameterOverrides` to the strategy payload in `backtest.json`, for example `"parameterOverrides": { "aroonFloor": 70 }`, and rerunning the backtest command above.
