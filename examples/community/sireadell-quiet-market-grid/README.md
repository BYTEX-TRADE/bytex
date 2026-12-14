# Quiet-market grid

Market: `SIM/BTCUSDT` spot, 1-minute bars, last price. Long only.

## The idea

Grids make money in a range and lose it in a trend. So this one is only allowed to run while the market
is quiet. It arms once ADX has stayed under a ceiling for several bars, lays a small buy grid under the
price sized from ATR, and stands down the moment ADX climbs over a higher line or the daily loss limit is
hit. When it stands down, it sells whatever it bought at market, so a trend that starts while the grid is
working cannot leave it holding inventory.

No other open entry uses `act.grid`. The two ADX lines (arm under 20, stand down over 25) give it
hysteresis, so it does not flicker on and off around one value.

## Rules

| Part | Rule |
| --- | --- |
| Quiet | `ind.adx` (14) under `adxMax` (20) for `quietBars` (10) bars in a row |
| Stand down | ADX over `adxExit` (25), or `risk.dailyLoss` (100 USDT) no longer ok |
| Grid range | from close minus `depthAtr` (3) ATR to close minus `gapAtr` (0.5) ATR, fixed when it arms |
| Grid | `levels` (5) buy levels, `profitPerGrid` (0.1 %) take-profit per level, `sizePerLevel` (0.01 BTC), post-only, good till cancelled |
| Exit | on stand down, `act.close` sells the whole position at market |

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the version 2 strategy document |
| `backtest.json` | the run configuration below |
| `result.json` | `result.json` written by the Engine for exactly that run |

## Reproduce

Engine commit `a0e400c` (main, 12 Dec 2026). From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-quiet-market-grid/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sireadell-quiet-market-grid/backtest.json --output ./reports
```

The Engine writes `reports/sireadell-quiet-market-grid/result.json`. Rerunning gives the same figures.

## Result (USDT)

Data: seed 7, 5,000 bars from 2025-01-01T00:01Z to 2025-01-04T11:20Z. Venue `SIM`, cash account,
1,000,000 USDT and 10 BTC to start.

| Figure | Value |
| --- | --- |
| Orders | 742 |
| Positions | 95, all closed |
| Total PnL | -172.21 USDT (-0.02 %) |
| Commissions | 294.98 USDT |
| Max drawdown | 173.83 USDT (0.02 %) |
| Profit factor | 0.14 |

**Read it honestly: this run loses money.** Before commissions the grid made about +123 USDT, then
paid 295 USDT in fees. Quiet spells on 1-minute bars are short, so most grids stand down before their
take-profits fill and are closed at market, which is also why few positions count as winners. The daily
loss limit keeps the damage small. A 50,000-bar run of the same generator ends -2,486.35 USDT after
4,741.56 USDT of fees, with the same pattern.
