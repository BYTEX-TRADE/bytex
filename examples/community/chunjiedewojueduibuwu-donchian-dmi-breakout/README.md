# Donchian DMI flow breakout

A long only breakout strategy for BTCUSDT. It enters when a completed one minute bar crosses above the high of the previous 20 bars, ADX is at least 20, +DI is above −DI, and MFI is at least 55. The entry therefore needs a range break, directional trend strength, and positive volume weighted flow on the same bar. It does not short and is intended as an educational starting point for liquid spot markets during sustained upward moves.

## Entry and exit rules

- `level.range` uses 20 completed bars and excludes the current bar. `cond.cross` requires the close to cross above that prior range high.
- ADX must be at least 20 and +DI must exceed −DI. MFI must be at least 55.
- The risk gate blocks new entries after the strategy has realized a 2% loss of free balance during the UTC day. After a losing close it waits five bars before allowing another entry. `onlyWhenFlat` prevents adding to an open position.
- The initial stop is two ATR below the signal close. The order's `riskPercent` sizing uses a 0.5% balance risk budget against that stop, then caps the order at 10,000 USDT and 10% of free quote balance. The caps can reduce the resulting risk below the budget. Gaps, fees, and execution can make realized loss differ from the estimate.
- `risk.exit` targets 2.5R, starts an ATR trail after 1R, and closes a position after 240 bars if neither exit has filled. The stop is a resting simulated stop order; the trail only tightens.

## Market, timeframe, and simulation assumptions

The included reproducible run uses the repository's generated SIM/BTCUSDT spot instrument and 5,000 one minute synthetic bars. These are deterministic random walk bars, not historical market data and not evidence of live profitability. The generator starts at 50,000 USDT on 2025-01-01 UTC and uses the fixed seed 7. Its instrument charges 0.10% maker and taker fees. The backtest uses the engine's OHLC path bar execution; the configuration does not set a separate slippage parameter.

To assess the idea on a real market, import an authorized BTCUSDT one minute dataset into a catalog with the same candle series, record its source, time window, acquisition steps, and checksum, then rerun the same configuration against that catalog. Keep the data period and catalog revision with any reported result.

## Reproduce

Run these commands from the repository root. The first command creates `./catalog`; the remaining commands validate the strategy against it and run the pinned backtest configuration.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/chunjiedewojueduibuwu-donchian-dmi-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/chunjiedewojueduibuwu-donchian-dmi-breakout/backtest.json
```

The engine writes the run result to `reports/chunjiedewojueduibuwu-donchian-dmi-breakout-5000/result.json`. Copy that unedited engine output into this directory as `result.json` when preparing the submission.

## Backtest results

Produced directly from the unedited engine output saved in [`result.json`](result.json) (`runId: chunjiedewojueduibuwu-donchian-dmi-breakout-5000`, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, 5,000 bars):

- Dataset: deterministic generated SIM/BTCUSDT, 5,000 one minute bars, seed 7.
- Orders / positions: 117 orders, 39 closed positions (0 open), 11 winners / 28 losers (28.21% win rate), average duration 38m 29s.
- Starting / ending USDT balance: `100,000.00` USDT → `99,353.06` USDT (`endingBalance: 99353.05761974`, BTC balance unchanged at `1.000000`).
- Total / realized P&L: `-646.94` USDT (`-0.65%`, `realizedPnl: -646.94238026`, `unrealizedPnl: 0`), total commissions: `778.46` USDT (`778.45980296`).
- Maximum drawdown: `718.92` USDT (`0.72%`, `maxDrawdown: 718.92013175`, `maxDrawdownPercent: 0.7184%`).
- Profit factor / expectancy: `0.37` / `-16.59` USDT (`sharpeRatio: -10.35`, `sortinoRatio: -9.74`).

Note: On a 5,000-bar synthetic random walk with 0.10% taker fees per side, commissions (`778.46` USDT) exceed the gross price edge (`+131.52` USDT before fees). Treat this as a reproducibility and execution-mechanics run, not evidence of profitability. The summary reports aggregate outcomes; it does not establish that the daily loss gate was reached or isolate which exit rule closed each position. Inspect the run decisions or use targeted scenarios to verify those individual branches.
