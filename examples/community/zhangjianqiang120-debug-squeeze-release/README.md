# Compressed-volatility trend entry (long only)

Community strategy for the Bytex DoraHacks hackathon, strategy track.
Engine: BYTEX 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
Author: zhangjianqiang120-debug. AI disclosure: drafted with an AI assistant
(Muse) on behalf of the account owner, who reviews and submits; every number
below comes from a run actually executed, and the engine backtest result is
reported exactly as produced (see "Reproduce").

## Idea

Most breakouts that fail do so because volatility was already extended when
price moved. This strategy inverts the usual order: it only buys while
volatility is still **compressed relative to its own recent history**, and
only when an uptrend is already established by independent measures. The
compression filter is the Bollinger band width expressed as a z-score over
its own 50-bar history, so "quiet" is defined relative to the instrument's
recent regime, not by an absolute width that would break when the price
scale changes. Trend confirmation comes from three unrelated families —
price location (close above band middle and 50-bar EMA), trend strength and
direction (ADX > 25, +DI > −DI), and momentum bounds (RSI 50–68, so the
trend is present but not yet overbought). No single indicator can trigger
an entry on its own.

This is not a parameter change of a shipped example: the examples are an EMA
cross, a range breakout-retest, and a support bounce; none uses a band-width
z-score, ADX/DI, or an RSI band as joint entry conditions.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (simulated venue, as in the shipped document
  examples), retargetable by editing the one `marketKey`.
- Input: 1-minute bars, evaluated on bar close (document default).
- Long only, spot-style: no shorting, no leverage, one position at a time
  (`onlyWhenFlat`, entry/manage phases).

## Entry (all must hold on the same bar close)

| # | Condition | Node |
|---|---|---|
| 1 | Band-width z-score (50 bars) < −0.5 — volatility compressed | `ind.bbands` → `ind.zscore` → `cond.compare` |
| 2 | Close > Bollinger middle (40, 2σ, typical price) | `cond.compare` |
| 3 | Close > EMA(50) | `ind.ema` → `cond.compare` |
| 4 | ADX(14) > 25 | `ind.adx` → `cond.compare` |
| 5 | +DI > −DI | `cond.compare` (wired a/b) |
| 6 | 50 < RSI(14) < 68 | two `cond.compare` |

## Exit and risk rules

- **Sizing:** `riskPercent` 0.5% of balance risked to the stop, with a hard
  `maxPercentOfBalance` cap of 25% notional, so a very tight stop can never
  turn into an outsized position.
- **Stop:** lower Bollinger band minus 0.5 × ATR(14) (`risk.exit`, level
  anchor; the same level and ATR are wired into the order node so sizing
  uses the real stop distance).
- **Target:** 2R. **Trail:** to breakeven after +1R. **Time stop:** 240 bars,
  so a position that goes nowhere is closed instead of tying up the slot.
- Worst planned loss per trade is 0.5% of balance plus fees/slippage; there
  is no averaging down, no martingale, and no re-entry while in a position.

All thresholds are document parameters (`bbPeriod`, `widthZPeriod`,
`squeezeZ`, `trendEma`, `adxMin`, `rsiLow`, `rsiHigh`, `riskPct`,
`stopBufferAtr`) with ranges, so a sweep can vary them without editing nodes.

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/zhangjianqiang120-debug-squeeze-release/strategy.json

# 2. Prepare the sample catalog (synthetic, seed 7 in TestData.RandomWalkBars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 3. Run the backtest; the engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/zhangjianqiang120-debug-squeeze-release/backtest.json \
  --output ./reports
```

`backtest.json` pins the venue (SIM cash, 1,000,000 USDT + 10 BTC starting
balances, as in `examples/configs/backtest-document.json`), the candle
series, and the document path. The submitted `result.json` is the engine's
own output from that config; check fills, final account value, and maximum
drawdown against it. Fees and fills are the simulated venue's defaults —
no fee model was tuned to flatter the result.

## Engine result (submitted result.json)

Run 2026-12-28 on the sample catalog above (20,000 synthetic 1-minute bars,
2025-01-01 to 2025-01-14, seed 7): 201 orders, 63 closed positions,
60.3% win rate (38/25), USDT 1,000,000.00 -> 1,050,244.37
(+50,244.37, +5.02%), fees 32,386.56 USDT, max drawdown 5,547.34 USDT
(0.54%), profit factor 2.81. Defaults bbPeriod=40 and adxMin=25 were chosen
after a small sweep on this catalog (bbPeriod 20/adxMin 20 gave -0.66%);
the catalog is a synthetic uptrend, so treat the sign as catalog-dependent,
not a performance claim. Rerunning the commands above reproduces these
figures exactly.

## Independent logic check (not the engine result)

Before submission the document logic was re-implemented independently in
Python (typical-price Bollinger, width z-score, Wilder RSI/ATR/ADX) and run
on 20,000 seeded synthetic 1-minute bars with regime blocks, 0.05% fee per
side, next-bar-open fills. Seed 20261228: 164 trades, 56.7% wins, exit mix
92 target / 51 stop / 20 breakeven / 1 time. Other seeds (1, 42, 777) gave
161–176 trades and 46.6–48.4% wins. The synthetic generator has net-positive
drift blocks, which flatters any long trend strategy, so these numbers are
evidence only that the logic fires, sizes, and exits as specified — they are
**not** a performance claim. The engine `result.json` on the sample catalog
is the reproducible evidence for this entry, whatever sign it has.
