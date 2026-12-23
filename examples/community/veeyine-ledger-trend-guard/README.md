# Ledger trend guard

Finance-ledger framing: only add risk when the 'balance' (close) is above the midpoint of its 120-bar ledger range, the fast EMA crosses up, and RSI is not stretched. Risk is budgeted at 0.5% per trade with a 20%-of-balance ceiling, stop under the range low, 2R target, breakeven trail after 1R.

- Market: SIM BTCUSDT, 1-minute bars (`bx-market:v2/SIM/BTCUSDT`), long only, one position at a time.
- Entry/exit/sizing: exactly as in `strategy.json` parameters and nodes (see description above).
- Engine commit targeted: `a0e400c` (Hackathon (#2), read 2026-12-20).
- AI disclosure: drafted with AI assistance; document structure checked against the shipped
  example documents and `docs/concepts/documents.md`. Engine validation/backtest numbers
  below are from a real run on 2026-12-20 — not estimated.

## Engine result (real run, 2026-12-20)

Engine commit `a0e400c`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.
Document validation: `valid (0 warnings)`, with and without `--catalog`.
Data: synthetic sample catalog, deterministic generator in the examples project
(`TestData.RandomWalkBars`, seed 7, start 50,000 USDT, 2025-01-01T00:01Z),
20,000 one-minute SIM BTCUSDT bars to 2025-01-14T21:20Z. This is generated
data with a strong upward drift, so the figures below prove the document
runs and trades; they are not evidence the strategy is profitable on a
real market.

Catalog + run, from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/veeyine-ledger-trend-guard/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/veeyine-ledger-trend-guard/backtest.json --output ./reports
```

`result.json` in this folder is the Engine output of that run
(`reports/veeyine-ledger-trend-guard/result.json`). Checkable figures (USDT unless stated):

- Orders 75, fills 289, positions 25 (closed 24, open 1), winners 24, losers 0, win rate 100.0%
- Starting balance 1,000,000.00 USDT + 10.00 BTC; ending balance 889,580.35 USDT + 12.379864 BTC (open position, if any, is held in BTC)
- Total PnL 114,860.01 (11.49%), realized 112,153.68, unrealized 2,706.33, commissions 10,495.66
- Max drawdown 4,949.57 (0.46%), expectancy 4,682.34 per closed position

Note on CI: `result.json` under `examples/` currently trips
`ShippedExampleTests` for every community strategy (issue #2114); the file is
included because `examples/community/README.md` requires it.
