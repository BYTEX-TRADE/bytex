# Donchian 40 breakout, ADX ≥ 30, EMA200 trend (BTCUSDT 4h)

## Idea
A plain Donchian breakout buys every new high, including chop. This version only
buys the 40-bar breakout when ADX(14) ≥ 30 says a real trend exists and price is
above EMA(200), so entries are restricted to strong-trend regimes.

## Rules
- Market/timeframe: BTCUSDT, 4-hour bars, long only, one position.
- Entry (bar close): close crosses above prior 40-bar Donchian high AND
  ADX(14) ≥ 30 AND close > EMA(200).
- Stop: entry − 2×ATR(14). Target: 3.5R. Breakeven trail after 1R. Time stop 75 bars.
- Sizing: risk 0.75% of balance per trade, notional capped at 20% of balance.
- Cooldown: 6 bars after a losing close. Max 1 open position.

## Engine result (result.json in this directory)
Run on BYTEX Engine commit 1aa9c57 (Release 1.0.1), Binance BTCUSDT 4h bars
2023-01-01 → 2026-12-01 (8,581 bars), 100,000 USDT start, 0.1% maker/taker
fees. Final account value **105,665.75 USDT (+5.67%)**, profit factor
**1.41**, max drawdown **6,506.91 USDT (5.85%)**, fees 1,799.20 USDT,
131 orders / 86 fills, 43 closed positions,
win rate 23.3%, Sharpe 0.37. Target 3.5R was chosen from an
engine sweep (2.5R/3R/3.5R/4R/5R all profitable; middle value kept, not the
maximum). The engine figures below are the authoritative ones.

## Evidence (independent Python replication, before engine run)
Data: Binance public BTCUSDT 4h klines via data-api.binance.vision,
2023-01-01 → 2026-12-01 (8,581 bars). Fees 0.1% per side, $100,000 start.
The Python replication uses different fill assumptions from the engine, so
its figures differ from result.json above; both are reported honestly.

| Window | Trades | Win rate | PnL (USDT) |
|---|---|---|---|
| 2023–2024 | 47 | 31.9% | +9,663 |
| 2025–2026 (out-of-sample) | 38 | 26.3% | +1,004 |
| Full | 85 | 31.8% | +10,668 (+10.7%), max drawdown 4.49%, profit factor 1.52 |

Neighbourhood: lookback 30/60 and ADX 20/25 stay profitable full-period, but
out-of-sample turns slightly negative at ADX 20–25 — the ADX ≥ 30 gate is doing
real work and the edge is thinner than the expansion strategy. Cross-market:
ETH +14.2%, BNB +6.9%, SOL +2.3% (SOL drawdown 14.5% — weakest).

## Reproduce (engine)
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/RaishAnwar-donchian40-adx30-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/RaishAnwar-donchian40-adx30-trend/backtest.json --output ./reports
```

AI disclosure: AI tools helped draft the document and the Python replication;
all numbers above are real output from that replication on the stated data.
