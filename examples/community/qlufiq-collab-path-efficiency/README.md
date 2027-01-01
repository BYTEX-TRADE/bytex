# Shock-Gated Range Breakout

A Bytex V2 JSON strategy for one-hour synthetic spot candles. The hypothesis is that a fresh range breakout carries a more coherent directional signal when the preceding path was predominantly upward and the trigger candle is within a volatility limit. The comparison removes only the directional filter so its effect is observable under the same risk and fill rules.

## Rules

| Step | Rule |
| --- | --- |
| Breakout | At bar close, detect an upward cross of the rolling high of the prior 24 completed bars. The trigger bar is excluded from the high calculation. An equality preserves the prior side of the crossing. |
| Path efficiency | Require CMO(12) ≥ +35. CMO is 100 times the signed net move divided by gross movement across 12 close-to-close changes, including the trigger close. The threshold corresponds to at least 67.5% of gross movement being upward. |
| Shock veto | Require positive Wilder ATR(14) and current true range ≤ 2.5 times current ATR(14). Both series incorporate the trigger bar. The test rejects larger shocks relative to the contemporaneous estimate. |
| Entry | Send a buy market order when flat. The sizing reference targets 25% of available USDT at signal valuation. Execution prices, quantity rounding and fees can change the realized allocation. |
| Exit | Anchor a stop below the actual entry fill by two ATR at the time protection attaches. Take profit at twice the rounded initial stop distance. Request a market exit after 24 bars if the position remains open. |

`baseline-strategy.json` keeps the rolling breakout, shock veto, sizing and exits. Warmup, starting balances, market data and execution settings are shared for each comparison pair.

## Fixture and limits

- Market `SIM/BTCUSDT`, spot cash, BTC quantities and USDT cash. Each seed produces 2,880 synthetic one-hour candles in four consecutive 720-bar regimes: upward trend, chop, downward trend, and shocks with recovery. The first slot opens at `2024-09-01T00:00:00Z` for development and `2025-01-01T00:00:00Z` for holdout. The import timestamps each observation at its close. Data is generated locally and independent of the strategy graph.
- Development seed `197103` and held-out seed `602533` were fixed before results. Both variants begin each run with 10,000 USDT and zero BTC. Maker and taker costs are 10 basis points per fill, with both doubled in the fee stress case.
- The primary configuration uses `ohlcPath`, available-size fills, a shared 1% volume budget for each bar, zero configured latency, deterministic limit fills on touch, and no additional one-tick slippage. Fill seed is `917211`. Bytex can price a market buy placed at the close halfway from that close toward the high of the completed bar. Protective exit triggers depend on its inferred intrabar path. Open positions, if any, are closed at the end. Synthetic candles cannot measure real liquidity, depth, latency, or expected return.

## Reproduce

Use the Bytex checkout at commit `3019939dab7045b6fc9102ba1a93f1e6407f760e` with .NET 10, Bash and Python 3.10 or later. The commands below start in the engine repository root with this directory present under `examples/community/`. The recorded environment was Linux with .NET SDK `10.0.116`.

```bash
dotnet build Bytex.slnx --configuration Release
entry=examples/community/qlufiq-collab-path-efficiency
bash "$entry/reproduce.sh" holdout strategy base
bash "$entry/reproduce.sh" holdout baseline base
bash "$entry/reproduce.sh" development strategy base
bash "$entry/reproduce.sh" development baseline base
bash "$entry/reproduce.sh" holdout strategy double-fee
bash "$entry/reproduce.sh" holdout baseline double-fee
```

Each run regenerates the input and writes its fixture manifest, CLI diagnostics and native report under the printed `.local/path-efficiency/run.*` directory. `backtest.json` is the primary holdout strategy configuration. `result.json` is the native JSON from that run. Run with `high-first` or `low-first` instead of `base` to check alternate OHLC traversal orders. Set `BYTEX_CLI_DLL` to the absolute path of a previously built Bytex `bytex.dll` when needed.

## Results

All runs use 2,880 bars and start with 10,000 USDT. Ending balance and fees are in USDT. Maximum drawdown is the percentage drop from an equity peak as reported by Bytex.

| Fixture and costs | Variant | Closed positions | Fills | Ending USDT | Net return | Max drawdown | Fees |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Development, 10 bps | Strategy | 34 | 68 | 10,116.80 | +1.17% | 3.50% | 175.28 |
| Development, 10 bps | Baseline | 41 | 82 | 9,978.64 | −0.21% | 4.82% | 210.66 |
| Holdout, 10 bps | Strategy | 36 | 72 | 9,868.37 | −1.32% | 4.56% | 182.15 |
| Holdout, 10 bps | Baseline | 37 | 74 | 9,930.62 | −0.69% | 4.31% | 187.88 |
| Holdout, 20 bps | Strategy | 36 | 72 | 9,692.02 | −3.08% | 5.13% | 361.13 |
| Holdout, 20 bps | Baseline | 37 | 74 | 9,748.25 | −2.52% | 4.88% | 372.40 |

The directional filter reduced the number of completed positions on both fixtures. Its simulated return and drawdown improved on the development fixture and deteriorated on holdout. Doubling fees deepened the loss for both variants. For this holdout, the high-first and low-first path variants produced the same fill counts, ending balances and drawdowns as the primary path. There were zero open positions and no strategy faults at every run's end. The configured liquidity bound did not constrain fills on the primary holdout run.

Grouping realized holdout P&L by the regime at entry gives +301.23 USDT in the upward regime, −176.11 in chop, zero in the bear regime, and −256.75 in the shock and recovery regime. The shock gate rejects large trigger bars, and losses can still occur on later entries and exits in an unstable regime.

The holdout input `bars.csv` has SHA-256 `8fe4534ce68a25ea64ee1d25cc25910a6bc026465c3690b12e83758f8b45d8fb`. A rerun after a fresh catalog import reproduced `fills.csv` and `orders.csv` byte for byte. The native result's performance and event data matched after excluding `runStarted`, `runFinished` and `elapsedSeconds`, which describe the execution itself.

Implementation and documentation were prepared with AI assistance and verified using the Bytex engine.
