# VWAP band + RSI recovery reversion

Long-only mean-reversion strategy document (Engine v2 JSON format, no C#).
It buys a stretched dip only after momentum starts recovering, instead of
catching the first oversold print.

## Idea

A close far below the daily VWAP lower band is a stretch, not a signal by
itself: in a trend it keeps stretching. This strategy waits for three things
to line up on the same bar close:

1. **Stretch** — close below the lower VWAP band (`level.vwapBands`,
   k = 2.5 sigma, 120-bar deviation window).
2. **Statistical extreme** — z-score of the close over 120 bars below -2.
3. **Recovery trigger** — RSI(14) crosses back above 32 on a bar close.

Only then does it buy, sized by risk (0.1% of balance per trade, capped at
10% of balance notional), with a 240-bar cooldown after any close
so one dip cannot retrigger the strategy repeatedly.

## Market and timeframe

- Instrument in the submitted document: `SIM/BTCUSDT` (the sample catalog
  instrument), 1-minute bars, last price. Retargeting to a live venue is one
  edit in `instruments` / `candleSeriesDefinitions`.
- Long only, one position at a time (`onlyWhenFlat`), phases separate entry
  scanning from position management.

## Exit and risk rules

- **Target:** the VWAP itself (`risk.exit` target anchored to the
  `bands:vwap` level) — the trade is a bet on returning to the mean, so the
  mean is the take-profit.
- **Stop:** 2 x ATR(14) below the fill price.
- **Trail:** stop moves to breakeven after +1R.
- **Time stop:** 240 bars; a reversion that has not happened in four hours of
  1-minute bars is treated as a failed thesis.
- **Sizing:** `riskPercent` 0.1% with the lower band as the sizing stop
  reference and a 10%-of-balance notional ceiling.

All thresholds are document parameters (`bandK`, `rsiRecovery`, `zEntry`,
`riskPct`, `stopAtr`, `cooldownBars`) so a sweep can vary them without
editing the graph.

## Backtest submitted with this entry

- Engine commit: `9a6856b11a0cf7aad80eb03e0866953200437563`
  (2026-12-21), .NET SDK 10.0.100, Linux x64.
- Data: the repository's own synthetic sample catalog, generated with
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`
  — 20,000 one-minute SIM/BTCUSDT bars, 2025-01-01T00:01Z to
  2025-01-14T21:20Z. This is generated random-walk data, **not** market
  history; it proves the document runs end to end and reproduces, it does
  not prove an edge.
- Starting balances: 1,000,000 USDT + 10 BTC (cash account, SIM venue,
  engine default fee/fill model, taker commissions as reported).

Result (`result.json`, run id `boyw1740-vwap-rsi-reversion`):

| Figure | Value |
| --- | --- |
| Orders / positions | 6 orders, 2 positions (2 closed, 0 open) |
| Win rate | 50% (1 winner, 1 loser) |
| USDT start -> end | 1,000,000.00 -> 999,923.65 |
| PnL | -76.35 USDT (-0.01%), fees 400.36 USDT |
| Max drawdown | 455.90 USDT (0.05%) |
| Profit factor | 0.80 |
| Avg duration | 42 minutes |

Honest read: on this synthetic series the strategy is roughly flat before
fees and slightly negative after them, with only two trades — the entry
filters are deliberately strict (2.5 sigma + z < -2), so the sample is too
small to judge the idea. Looser settings tried during development
(k = 1.5, z < -1, risk 0.5%) traded 12 times and lost more (-0.33%), mostly
to commissions, which is why the submitted defaults favour selectivity and
small risk per trade. A real evaluation needs archived venue data over a
ranging period; the configuration below is the starting point for that.

## Reproduce

From the repository root, with this directory copied to
`examples/community/boyw1740-vwap-rsi-reversion/`:

```sh
# 1. sample catalog (skip if you already have one)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/boyw1740-vwap-rsi-reversion/strategy.json \
  --catalog ./catalog

# 3. run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/boyw1740-vwap-rsi-reversion/backtest.json \
  --output ./reports
```

`backtest.json` paths are relative to this directory
(`../../catalog`, `./strategy.json`); adjust `catalogPath` if your catalog
lives elsewhere. The run writes `reports/boyw1740-vwap-rsi-reversion/result.json`;
the figures above should match exactly on the same engine commit and catalog.
