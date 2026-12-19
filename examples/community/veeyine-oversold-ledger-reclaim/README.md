# Oversold ledger reclaim

Mean-reversion reclaim: price is in the lower half of its 240-bar ledger range and RSI is washed out (<45), then the close reclaims the 10-bar EMA. Stop under the range low, target back at the range midpoint — buying the discount only once it starts recovering, not while it falls.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/veeyine-oversold-ledger-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/veeyine-oversold-ledger-reclaim/backtest.json --output ./reports
```

`result.json` in this folder is the Engine output of that run
(`reports/veeyine-oversold-ledger-reclaim/result.json`). Checkable figures (USDT unless stated):

- Orders 183, fills 122, positions 61 (closed 61, open 0), winners 21, losers 40, win rate 34.4%
- Starting balance 1,000,000.00 USDT + 10.00 BTC; ending balance 999,827.81 USDT + 10.000000 BTC (open position, if any, is held in BTC)
- Total PnL -172.19 (-0.02%), realized -172.19, unrealized 0.00, commissions 837.25
- Max drawdown 355.04 (0.04%), expectancy -2.82 per closed position

Note on CI: `result.json` under `examples/` currently trips
`ShippedExampleTests` for every community strategy (issue #2114); the file is
included because `examples/community/README.md` requires it.
