# Compression breakout

A long-only spot strategy that waits for volatility to compress, then buys a Donchian breakout only when the broader ETH-USDT trend is already up. The document uses built-in V2 nodes only.

## Thesis

ETH-USDT often spends several 4-hour bars in a tight range: Bollinger Bands sit inside the Keltner Channel. That squeeze is a pause, not a trade. The trade is the first close that breaks the prior 20-bar Donchian high **after** the squeeze has held, and only if ADX, directional movement and the EMA slope all say the market is trending up. The stop sits under the Donchian low, padded by half an ATR, so a failed breakout is cut quickly. A winner is given room to a 2.5R target, with the stop moved to breakeven after 1R.

This is a regime-filtered breakout, not an EMA cross and not an RSI threshold with new numbers.

## Market and data

| Item | Value |
| --- | --- |
| Venue / market | OKX spot `ETH-USDT` (`bx-market:v2/OKX/ETH-USDT`) |
| Candle series | `bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider` |
| Window | 2024-12-01 00:00 UTC inclusive to 2026-12-01 00:00 UTC exclusive |
| Bars | 4,380 confirmed 4h candles |
| Source | OKX public REST, no API key: `/api/v5/market/history-candles` and `/api/v5/public/instruments` |
| Engine | commit `3019939dab7045b6fc9102ba1a93f1e6407f760e` (Engine 1.0.3) |

OKX was used because the public Bybit and Binance endpoints returned HTTP 403/451 from the machine that produced this run. The download script talks only to OKX public endpoints.

Recorded SHA-256 of the files written by `fetch_data.py` on 2027-01-02:

| File | SHA-256 |
| --- | --- |
| `okx-eth-usdt-4h.csv` | `5aaf955bcf029e367b15c1392c3b2fed35c8a4de3a600deffc2df94459276630` |
| `okx-eth-usdt.json` | `0076f962582c24e78d1d6d6738d2a0d735747950bc039459573751332f0c9dbf` |

A second download on the same day reproduced both hashes. The CSV and catalog are not committed.

## Entry

All of the following must be true on the same 4h close:

1. **Compression.** Bollinger(20, 2) is strictly inside Keltner(20, 1.5, ATR 10): BB upper < KC upper and BB lower > KC lower. The squeeze must hold for 4 consecutive bars.
2. **Setup window.** After the last bar of a held squeeze, entries are allowed for 12 bars (two days). A latch remembers that a squeeze happened; `cond.time.afterBars` closes the window.
3. **Breakout.** The close crosses above the Donchian(20) upper band computed with `excludeCurrent: true`, so the current bar can break the prior channel.
4. **Trend filter.** ADX(14) ≥ 20, +DI > −DI, EMA(50) slope over 6 bars > 0, and close > EMA(50).
5. **Risk gates.** Daily realised loss is under 2% of free USDT, the strategy is not in a 6-bar cooldown after a losing close, net exposure is under 25,000 USDT, and fewer than one position is open on the instrument.

The buy is a market order, only when flat. Size is `riskPercent` 1% of the free quote balance against the computed stop, capped at 25% of the free balance.

## Exit and risk

The protective stop is the Donchian lower band minus 0.5 × ATR(14). The same price is wired into order sizing and `risk.exit`.

| Rule | Setting |
| --- | --- |
| Stop | Donchian low − 0.5 ATR |
| Target | 2.5R from the fill |
| Trail | After 1R, move the stop to breakeven |
| Time stop | 42 bars (7 days) |
| Daily loss | 2% of free balance, UTC day |
| Cooldown | 6 bars after a losing close |
| Exposure cap | 25,000 USDT notional |
| Positions | At most one on ETH-USDT |

Spot cash cannot short, so the document never sells to open.

## Parameters

| Name | Default | Role |
| --- | --- | --- |
| `bbPeriod` / `bbK` | 20 / 2 | Bollinger squeeze bands |
| `kcPeriod` / `kcK` / `kcAtr` | 20 / 1.5 / 10 | Keltner squeeze bands |
| `squeezeBars` | 4 | Bars the squeeze must hold |
| `setupBars` | 12 | Bars a held squeeze stays tradable |
| `donchian` | 20 | Breakout channel |
| `adxPeriod` / `adxMin` | 14 / 20 | Trend-strength filter |
| `emaPeriod` / `slopeBars` | 50 / 6 | Trend direction filter |
| `atrPeriod` / `atrPad` | 14 / 0.5 | Stop distance |
| `riskPct` / `maxBalancePct` | 1 / 25 | Risk sizing and balance cap |
| `targetR` / `trailAfterR` | 2.5 / 1 | Target and breakeven trail |
| `timeStop` | 42 | Maximum bars in a trade |
| `dailyLossPct` / `cooldownBars` / `maxNotional` | 2 / 6 / 25000 | Account-level gates |

## Reproduce

From the repository root, with .NET 10 and Python 3:

```bash
python3 examples/community/massnaev-compression-breakout/fetch_data.py
# prints the SHA-256 values above

dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file data/massnaev-compression-breakout/okx-eth-usdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file data/massnaev-compression-breakout/okx-eth-usdt-4h.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/ETH-USDT \
  --candle-series bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/massnaev-compression-breakout/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/massnaev-compression-breakout/backtest.json \
  --output ./reports
```

`documents validate` on this catalog reported `valid (0 warnings)`. The engine writes `reports/massnaev-compression-breakout/result.json` and `tearsheet.html`.

### Backtest assumptions

| Setting | Value |
| --- | --- |
| Starting balance | 100,000 USDT, cash account, venue OKX |
| Fees | Instrument maker 0.0008 / taker 0.001 (OKX spot family rates stored by the engine adapter) |
| Fill model | Limit fill probability 1, slippage probability 0, seed 42 |
| Bar execution | OHLC path |
| End of run | `closePositionsAtEnd: true` |
| Paths | Relative to the repository root |

## Results

Figures below are from the submitted `result.json` (run id `massnaev-compression-breakout`). Currency is USDT unless noted. A second run produced the same orders, fills, positions and currency statistics; `result.json` itself differs only in wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`).

| Metric | Value |
| --- | --- |
| Iterations / bars | 4,380 |
| Orders | 34 |
| Fills | 20 |
| Positions | 10 (10 closed, 0 open) |
| Winners / losers | 5 / 5 |
| Win rate | 50% (`trades.winRate` = 0.5) |
| Starting balance | 100,000 USDT |
| Ending balance | 99,616.64225266 USDT |
| Net / realised PnL | −383.35774734 USDT (−0.38335774734%) |
| Fees | 272.15169835 USDT |
| Max drawdown | 3,284.01799719 USDT (3.1926080717540244%) |
| Profit factor | 0.910993962230558 |
| Expectancy | −38.335774734 USDT per closed trade |
| Sharpe / Sortino | −0.07109453377411838 / −0.099760268904609 |

Closed trades in `result.json`:

`exitReason` is the engine's own label. A `market` exit after 42 bars is the time stop; the 2026-01-02 trade closed at the entry price on a stop after the breakeven trail.

| Opened (UTC) | Closed (UTC) | Entry | Exit | Realised PnL | `exitReason` |
| --- | --- | --- | --- | --- | --- |
| 2025-05-09 04:00 | 2025-05-16 04:00 | 2379.12 | 2582.48 | +308.09366896 | market |
| 2025-07-15 20:00 | 2025-07-20 16:00 | 3141.00 | 3810.28 | +2516.05882718 | target |
| 2025-07-27 20:00 | 2025-08-01 16:00 | 3876.58 | 3537.98 | −1062.02906329 | stop |
| 2025-09-12 00:00 | 2025-09-19 00:00 | 4522.94 | 4546.89 | +58.29203924 | market |
| 2025-10-06 12:00 | 2025-10-09 08:00 | 4683.41 | 4393.97 | −1089.23260429 | stop |
| 2026-01-02 08:00 | 2026-01-08 12:00 | 3058.28 | 3058.28 | −42.66961800 | stop |
| 2026-04-17 12:00 | 2026-04-19 20:00 | 2449.48 | 2262.69 | −1075.50223102 | stop |
| 2026-07-02 08:00 | 2026-07-09 08:00 | 1652.70 | 1742.70 | +741.77065072 | market |
| 2026-07-14 12:00 | 2026-07-21 12:00 | 1882.04 | 1927.62 | +299.52529211 | market |
| 2026-10-21 12:00 | 2026-10-24 12:00 | 2514.12 | 2310.51 | −1037.66470895 | stop |

The first trade is in May 2025: the opening months are warm-up plus a market that did not produce a filtered squeeze breakout. Profit is not the acceptance criterion. On this window the rules traded, stayed inside a 3.19% drawdown, and finished slightly negative after fees.

## Limitations

- One market, one timeframe, one two-year window. No walk-forward split and no other symbols.
- Bar backtests walk an OHLC path. Stops and targets can fill inside a bar; they are not tick reconstructions.
- OKX can revise historical candles. Re-download and compare the SHA-256 values before treating a mismatch as an engine bug.
- Fees are the adapter's published OKX spot family rates, not a specific account tier.
- The strategy is long-only. A downtrend after a squeeze is ignored rather than shorted.
- Ten trades is a small sample. The 50% win rate and profit factor below 1 do not support a claim of edge.
- Indicator warm-up consumes the first bars of the catalog; those bars cannot produce a signal.
- Public endpoints can be geo-blocked. The script needs HTTPS access to `www.okx.com`.

## AI disclosure

The strategy document, data script, backtest configuration and this README were prepared with an AI coding agent. The data download, catalog import, document validation and both backtests were run on the agent machine; every figure above is taken from that real `result.json` and tearsheet, not estimated.
