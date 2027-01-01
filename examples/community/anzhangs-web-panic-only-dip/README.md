# Panic-only dip — the best trade was no trade

DoraHacks hackathon, **Community strategy** track. Engine commit `a0e400c`.
Drafted with AI assistance; every number below is real output from runs on
2026-12-19, checked against the logs in this submission folder.

## The idea

BTC fell about 48% over the data window (89,921 → 46,787 USDT). Most
dip-buying rules I tried in a quick Python sweep lost heavily in that regime
(RSI<25 mean reversion: about −44% compounded; buy every −3%/24h drop:
about −28%). The counter-intuitive result: the only variant that stayed
positive was the one that almost never trades.

This strategy is long-only and buys BTC-USDT 1h bars only when **both**:

- z-score(120) of close < −2.5 (a genuine panic stretch), and
- close > EMA(500) (the panic is inside an uptrend, not a falling knife).

Exit: +2% target, −2% stop, 72-bar time stop (`risk.exit`). Size 0.1 BTC,
one position at a time (`onlyWhenFlat`).

## Data (real, reproducible)

- Source: OKX public REST `history-candles`, BTC-USDT, 1H, 9,000 bars,
  2025-12-09T04:00Z → 2026-12-19T03:00Z.
- CSV SHA-256: `50d93eafd885d202a30c15fe2e0800ee4fab85a27559e8a83b0c6089b26f262d`
- Catalog: `catalog fetch-instruments --venue OKX --quote USDT`, then
  `catalog import-csv` with instrument `bx-market:v2/OKX/BTC-USDT` and
  candle series `bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider`,
  `--timestamp-format unix_ms`.

## Reproduce

```sh
dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/<handle>-panic-only-dip/strategy.json --catalog ./catalog
# Panic-only dip (the best trade was no trade): valid (0 warnings)

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/<handle>-panic-only-dip/backtest.json --output ./reports
```

## Result (from `result.json`, 100,000 USDT start)

```text
Period:      2025-12-09T04:00:00Z -> 2026-12-19T03:00:00Z
Iterations:  9000 in 1.588s
Orders:      15   Positions: 5 (closed 5, open 0)
Win rate:    60.0 %   Winners: 3   Losers: 2
[USDT] start 100,000.00  end 100,059.88  pnl +59.88 (+0.06%)
       fees 77.15  max drawdown 389.11 (0.39%)  profit factor 1.16
```

Honest caveats: 5 trades is a tiny sample — this is evidence that *not
trading* beat dip-buying in a −48% year, not proof of a durable edge. Fees
(77.15 USDT) ate more than the net profit. Neighbour check from the Python
sweep: z<−2 with the same trend filter also stayed positive (+2.3%
compounded, 10 trades); removing the trend filter turned it negative.
