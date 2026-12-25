# Samb capped-bid dip

Original community strategy for the Bytex hackathon Community strategy track.

## Idea
Capped-bid dip buying adapted from my Samb limit-order book: tiny fixed bid
size (0.002 BTC, ~0.1% of a 100,000 USDT balance at ~50k), never chase
strength — entry only when EMA8 crosses below EMA34 (weakness), long-only,
one position at a time (`onlyWhenFlat`), exits +2% target / -1% stop /
120-bar time stop via `risk.exit`.

Market: SIM BTCUSDT, 1-minute candles (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
Starting balance 100,000 USDT. Fees/fills: engine SIM defaults (taker commission
as reported in result.json).

## Reproduce
Engine commit: 0cc833dadc17d5e616a2109f1c7f184541184ab8
Synthetic catalog (deterministic sample generator):
```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ShisAngMoeBie-samb-capped-bid-dip/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ShisAngMoeBie-samb-capped-bid-dip/backtest.json --output ./reports
```

## Result (result.json, USDT)
20,000 bars, 2025-01-01 to 2025-01-14 (synthetic sample data).
Orders 450, positions 115 (114 closed, 1 open), win rate 52.6% (60W/54L).
USDT start 100,000, end 99,826.41 cash + 0.002 BTC open; total PnL +15.73 USDT
(+0.02%), realized +15.06, fees 31.38, max drawdown 9.33 USDT (0.01%),
profit factor 1.40. Capital-preservation shape, not a profit claim.

AI disclosure: drafted with AI assistance (Muse); I ran and checked the result myself.
