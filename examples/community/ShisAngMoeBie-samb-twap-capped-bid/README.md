# Samb TWAP capped-bid

Execution-first community strategy. Signal is intentionally simple
(EMA8 crosses below EMA34 = bid weakness, long-only, one position,
exits +2% / -1% / 120 bars); the contribution is execution:
the entry order is **worked TWAP** (`work: {algorithm: twap,
horizonMinutes: 5, intervalMinutes: 1}` — five pieces, a piece a
minute) under a hard `maxNotional` ceiling of 150 USDT, adapted
from the Samb limit-order book's capped-bid rule: never pay full
book impact for size in one piece.

Market: SIM BTCUSDT 1-minute. Size 0.002 BTC. Start 100,000 USDT.

## Reproduce
```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ShisAngMoeBie-samb-twap-capped-bid/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ShisAngMoeBie-samb-twap-capped-bid/backtest.json --output ./reports
```

## Evidence (own simulator, synthetic, seed 20261226, 20,000 bars)
TWAP vs identical signal as one market order, 0.08% impact model:
market: 142 trades, win 37.3%, PnL -48.59 USDT, impact cost 10.14, max DD 49.31.
TWAP:   140 trades, win 39.3%, PnL -42.03 USDT, impact cost 2.00, max DD 42.85.
TWAP cut modeled impact cost ~80% and improved PnL by 6.56 USDT.
Synthetic data, negative PnL — execution-quality claim only, not profit.
## Engine evidence (Bytex validate + backtest, 2026-12-26)
Validate: valid (0 warnings). Backtest on the sample catalog
(20,000 SIM BTCUSDT 1m bars): 1,025 orders, 115 positions
(114 closed, 1 open), win rate 52.6%, PnL +15.12 USDT (+0.02%),
fees 29.98 USDT, max drawdown 9.07 USDT, Sharpe 6.15,
profit factor 1.41. TWAP slices worked as 5 pieces a minute apart
(engine TwapSchedule logs). Full engine output in result.json.
Synthetic sample data — not a profit claim.

AI disclosure: drafted with AI assistance (Muse); I ran and checked the result myself.
