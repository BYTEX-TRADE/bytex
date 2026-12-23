# Discount harvest

Harvests a discount: close within 0.5% of the 90-bar range low, below the 50-bar EMA (cheap versus trend), RSI under 40, and price has held above the low for 5 bars. Small fixed size, stop under support, target the range midpoint.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/veeyine-discount-harvest/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/veeyine-discount-harvest/backtest.json --output ./reports
```

`result.json` in this folder is the Engine output of that run
(`reports/veeyine-discount-harvest/result.json`). Checkable figures (USDT unless stated):

- Orders 77, fills 51, positions 26 (closed 25, open 1), winners 7, losers 18, win rate 28.0%
- Starting balance 1,000,000.00 USDT + 10.00 BTC; ending balance 994,813.80 USDT + 10.100000 BTC (open position, if any, is held in BTC)
- Total PnL 4,279.87 (0.43%), realized -262.20, unrealized 4,542.07, commissions 253.08
- Max drawdown 276.34 (0.03%), expectancy -10.29 per closed position

Note on CI: `result.json` under `examples/` currently trips
`ShippedExampleTests` for every community strategy (issue #2114); the file is
included because `examples/community/README.md` requires it.
