# Horizon consensus (buahrasa01-hub)

Long-only regime strategy on 1-hour bars. Entry requires two trend horizons
to agree the regime is up; exit fires when either horizon flips down; after a
losing close the strategy sits out one week. The consensus filters weak
trends, the either-exit cuts drawdown versus waiting for both horizons, and
the cooldown stops the whipsaw re-entries that dominated fees and bear-market
losses in earlier versions.

- **Entry (flat):** EMA(168) > EMA(720) — one week vs thirty days of 1h bars —
  AND close > SMA(1440) — sixty days — AND not in cooldown. Market buy, 80%
  of balance.
- **Exit (long):** EMA(168) < EMA(720) OR close < SMA(1440). Market close.
- **Cooldown:** 168 bars (one week) with no entry after a losing position
  closes (`risk.cooldown`, `afterAnyClose: false`).
- **Risk:** no stop/target; 80% sizing cap + cash buffer + flat in down
  regimes + cooldown. This is **not** a low-risk strategy: median max
  drawdown across 23 unseen asset-year folds was 32.7%, and the worst fold
  lost 31.7%.
- **Market:** Binance spot, 1h provider bars, cash, 100,000 USDT start,
  0.1% maker/taker fee, OHLC-path execution. Submitted `result.json` is
  BTCUSDT 2025: 5 positions, final 114,371.56 USDT (+14.37%), max DD
  11.05%, Sharpe 0.76, profit factor 3.14, fees 933.01 USDT, win rate 40%
  (2 winners, 3 losers).

Parameters are calendar-round (week / month / 60 days / one-week cooldown),
frozen before each out-of-sample test, not grid maxima.

## Pre-registration history (no tuning on test sets)

- **v1** both-exit frozen before BTC 2025: +10.81%, DD 15.0%; inverse −8.91%.
- **v2** either-exit pre-registered before downloading ETH/SOL/BNB 2025 +
  BTC 2021–22; adopted only because median DD fell (29.2% → 23.5%) with
  median return not dropping (25.0% → 25.2%).
- **v3** five one-change variants pre-registered before downloading unseen
  XRP/ADA/DOGE/LINK 2021–25, ETH 2021–22 and BTC 2020 (276 monthly zips,
  every zip CHECKSUM-verified): 10% stop, stop+breakeven trail, 168-bar
  loss cooldown, 24-bar entry hold, rising-regime slope filter. Adoption
  rule across 23 unseen asset-year folds: median DD strictly lower, median
  return within 2pp, worst fold within 5pp of v2. **Only the cooldown
  passed**; stop/trail/hold/slope were rejected and are not in the strategy.

## v3 unseen results (23 folds, python replica cross-checked vs engine)

| Variant | Median return | Median max DD | Worst fold | Positive folds | Median fees |
| --- | ---: | ---: | ---: | ---: | ---: |
| v2 either-exit | +12.11% | 35.70% | −44.50% | 14/23 | 3,422 |
| **v3 + cooldown** | **+15.37%** | **32.69%** | **−31.72%** | **15/23** | **1,169** |
| Inverse control | −6.85% | 39.55% | −42.98% | 9/23 | 4,007 |
| 10% stop (rejected) | +12.11% | 35.78% | −47.78% | 14/23 | 3,422 |
| Stop+trail (rejected) | +0.02% | 36.30% | −48.62% | 12/23 | 3,551 |
| Hold-24 (rejected) | +7.18% | 33.55% | −42.75% | 14/23 | 1,110 |
| Slope filter (rejected) | −1.96% | 38.38% | −49.08% | 11/23 | 1,828 |

Bear folds improve but stay negative: LINK 2022 −44.50% → −31.72%,
ADA 2022 −27.58% → −15.83%, DOGE 2022 −32.92% → −12.09%, XRP 2022
−27.04% → −24.38%; ETH 2022 worsened −6.90% → −19.46% (cooldown missed the
relief rally). Fee sensitivity: at 0.2%/side v3 median +13.90% DD 33.69%
vs v2 +8.57% DD 38.65%; at 0.05% v3 +16.11% vs v2 +13.92%.

Seen-set sanity (BTC/ETH/SOL/BNB yearly folds, v3 vs v2): BTC 2021
+26.57/+11.42, 2022 −21.83/−27.50, 2023 +34.50/+38.78, 2024 +14.45/+12.83,
2025 +14.36/+10.20 (engine +14.37); ETH 2025 +43.07/+60.82 and SOL 2025
+1.73/+9.72 are the honest costs — cooldown sits out some winning re-entries.

Caveats: trade counts per fold are small; full-period 2021–25 drawdowns on
altcoins reached 57–78% even with cooldown (compounding through the 2022
bear), and buy-and-hold beat the strategy in strong bull years. Exchange
outage gaps exist in the source bars (e.g. 13 missing hours in 2021 folds);
they are left as-is, not interpolated. Past folds do not guarantee future
returns.

## Data and reproduction

Binance Vision spot monthly 1h klines, every zip verified against its
published `.CHECKSUM`. Build the BTC 2025 catalog (`catalog add-instrument`
BTCUSDT spot tick 0.01 step 0.00001 min-notional 5 fees 0.001;
`catalog import-csv --kind bars --candle-series
bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider --timestamp-format
unix_ms` into `./catalog1h-out`), then from repo root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buahrasa01-hub-horizon-consensus/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buahrasa01-hub-horizon-consensus/backtest.json --output ./reports
```

`documents validate`: valid, 0 warnings. Three engine reruns reproduced
identical figures (114,371.56 USDT, DD 11.05%, fees 933.01, 5 positions);
the python replica matches the engine on BTC 2025 (+14.36% vs +14.37%,
fees 932 vs 933). This replaces an earlier failed-auction design that lost
−3.02% out of sample.
