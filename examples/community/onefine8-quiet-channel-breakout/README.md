# Quiet-channel breakout (BTCUSDT 4h)

A long-only channel breakout that refuses to chase. Most breakout rules buy
any close above the channel high, including the ones that happen after price
has already travelled a long way inside a wide, noisy range. This strategy
adds one condition: the 55-bar channel itself must still be **quiet** —
narrower than 8× ATR(14) — at the moment of the break. The entry is then a
fresh expansion out of compression, not a late entry into an extended move.
There is no fixed profit target; the position rides until price closes below
the 20-bar low, with a 2× ATR stop underneath it the whole time.

This is a community strategy document for the DoraHacks hackathon
(community strategy track). It is original work written for this submission;
the channel-breakout family is old, the quiet-channel gate, the exit pairing
and the risk rules below are the entry's own.

## Rules

Market: OKX `BTC-USDT` spot, 4-hour candles, long only, one position at a time.

Entry, evaluated on bar close, all three required:

1. **Breakout** — close crosses above the highest high of the previous
   55 bars (Donchian upper, current bar excluded).
2. **Quiet channel** — the 55-bar range (upper − lower) is narrower than
   8× ATR(14).
3. **Cooldown clear** — at least 6 bars have passed since a losing position
   closed.

Exit, whichever comes first:

- **Protective stop** at entry − 2× ATR(14), placed when the position opens
  (`risk.exit`, anchored to the fill).
- **Channel exit** — close crosses below the lowest low of the previous
  20 bars; the position is flattened with a reduce-only market order.

No target, no trailing: a trend trade is allowed to become large, and the
20-bar low is what says the trend is over.

Sizing and risk:

- Risk 1% of the balance per trade, measured to the ATR stop
  (`riskPercent`), with a hard ceiling of 25% of the balance in notional, so
  a quiet market with a near stop cannot stake the account.
- One position at a time (`onlyWhenFlat`, plus entry/manage phases: entry
  conditions are only active while flat, the channel exit only while in a
  position).

Parameters (all exposed in `strategy.json`): `entryLookback` 55,
`exitLookback` 20, `maxWidthAtr` 8, `stopAtr` 2, `riskPct` 1,
`cooldownBars` 6. These are conventional round values, not the output of an
optimisation sweep; the sensitivity table below shows the neighbourhood.

## Backtest

Configuration: `backtest.json` — 100,000 USDT starting balance, cash account,
OKX venue, instrument from `instrument.json` (price increment 0.1, size
increment 0.00001, maker/taker fee 0.1% each; the 0.1% taker rate is a
conservative assumption, above OKX's standard spot taker fee). Every fill in
the run is a taker fill, so commissions are charged at 0.1% on both sides.
No slippage model beyond the engine's bar matching.

Data: OKX public `BTC-USDT` 4h candles, 13,061 confirmed bars,
2021-01-01T00:00Z to 2026-12-17T16:00Z (bar open times), fetched with
`fetch-data.py` in this directory (public API, no key; the script pins the
same start and end so a re-run returns the same window). The CSV used for
the submitted run has SHA-256
`b0825451c9aed1030a6192ce356831439dabb1a8fb48f3afb8a6fda1eec4e534`.
Engine: BYTEX Engine 1.0.1, main commit `9a6856b11a0cf7aad80eb03e0866953200437563`
(release commit `1aa9c57`). Re-run on 2026-12-22 at the organisers' request
to re-check strategies against Engine 1.0.1; the previous submitted run was
on commit `a0e400c3438e29dd0839bca6b081491c097606b2` and reported 87
positions, 34.5% win rate, +28,686.94 USDT (+28.69%), max drawdown 8.64%,
profit factor 1.68. The 1.0.1 figures below are lower and are reported as
measured; the strategy document, parameters and data are unchanged.

Headline figures from the submitted `result.json` (all USDT):

| Figure | Value |
|---|---|
| Period | 2021-01-01 → 2026-12-17 (13,061 bars) |
| Orders / positions | 217 / 89 (89 closed, 0 open) |
| Win rate | 31.5% (28 winners, 61 losers) |
| Start → end balance | 100,000.00 → 116,737.20 |
| Total P&L | +16,737.20 (+16.74%) |
| Commissions paid | 4,618.13 |
| Max drawdown | 9,825.73 (9.46%) |
| Profit factor | 1.38 |
| Sharpe / Sortino | 0.36 / 0.56 |
| Expectancy per position | +188.06 |
| Average winner / loser | +2,181.98 / −727.18 |
| Largest winner / loser | +12,975.28 / −1,210.80 |
| Average duration | ≈ 6.0 days |

The shape is the classic trend-following one: it loses small and often
(average loser −727, capped near the 1% risk budget) and wins rarely and
large. One position (+12,975) is most of the total profit, which is
exactly why the sensitivity and cross-market checks below matter more than
the headline number.

### Sensitivity (previous engine `a0e400c`, same data, one parameter changed)

These neighbouring-parameter runs were measured on the previous engine
commit and have not been re-run on Engine 1.0.1; treat them as a shape
check, not as 1.0.1 figures. Run with `parameterOverrides` on the
submitted configuration:

| Change | P&L (USDT) | Positions | Profit factor | Max DD |
|---|---:|---:|---:|---:|
| Submitted (55 / 8×ATR / exit 20 / stop 2×ATR) | +28,687 | 87 | 1.68 | 8.6% |
| Entry channel 40 | +47,278 | 102 | 1.85 | 8.2% |
| Entry channel 70 | +21,458 | 69 | 1.60 | 8.8% |
| Width gate 6×ATR | +21,326 | 54 | 1.88 | 8.0% |
| Width gate 10×ATR | +34,020 | 91 | 1.72 | 9.9% |
| Width gate effectively off (30×ATR) | +33,485 | 92 | 1.70 | 7.9% |
| Exit channel 15 | +27,041 | 95 | 1.59 | 7.1% |
| Exit channel 25 | +27,296 | 82 | 1.63 | 10.9% |
| Stop 1.5×ATR | +32,039 | 92 | 1.77 | 9.7% |
| Stop 2.5×ATR | +23,162 | 85 | 1.54 | 7.3% |
| Cooldown 0 | +29,785 | 87 | 1.70 | 8.6% |

Read honestly: every neighbouring value is profitable, so the result is not
a knife-edge fit — but the width gate does not raise total P&L on this
window versus switching it off; what it does is take 5 fewer trades and skip
the widest-range chases, at a similar drawdown. The submitted parameters
were kept at the round values rather than moved to the best cell of this
table.

### Cross-market check

Measured on the previous engine commit `a0e400c`, not re-run on 1.0.1.
The identical document and parameters, retargeted to OKX `ETH-USDT` 4h over
the same window (13,061 bars, same 100,000 USDT, 0.1% fees): **+34,818 USDT
(+34.8%), 93 positions, profit factor 1.58, max drawdown 10.1%, Sharpe
0.53.** The rules were not tuned on ETH; this is reported as a
generalisation check, not as a second submission.

## Reproduce

From the repository root:

```sh
# 1. Fetch the data (public OKX API, no key) and check it
python3 examples/community/onefine8-quiet-channel-breakout/fetch-data.py
sha256sum btcusdt-4h.csv
# b0825451c9aed1030a6192ce356831439dabb1a8fb48f3afb8a6fda1eec4e534

# 2. Build a catalog with the submitted instrument and bars
dotnet run --project src/Bytex.Cli -c Release -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/onefine8-quiet-channel-breakout/instrument.json
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv \
  --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 3. Validate the document against that catalog
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/onefine8-quiet-channel-breakout/strategy.json \
  --catalog ./catalog
# Quiet-channel breakout (BTCUSDT 4h): valid (0 warnings)

# 4. Run the backtest
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/onefine8-quiet-channel-breakout/backtest.json \
  --output ./reports
```

Expected summary on Engine 1.0.1 (main `9a6856b`): 13,061 iterations,
217 orders, 89 positions, 100,000.00 → 116,737.20 USDT, max drawdown
9,825.73 (9.46%), profit factor 1.38. The run was executed twice and
produced identical
figures both times. `reports/quiet-channel-breakout/result.json` should
match the submitted `result.json` on every figure above (run timestamps and
elapsed time aside).

## Caveats

- Bar-close evaluation and bar matching: fills are at engine bar prices, no
  order-book depth, spread or partial-fill modelling, and no funding (spot).
- One market, one window, long only: a multi-year BTC downtrend with no
  qualifying breakouts would leave this flat, which is safe but earns
  nothing; a choppy sideways market is where the 61 small losses come from.
- Past backtest performance is not a promise; the point of the entry is a
  readable, reproducible document that exercises the Donchian, ATR, math,
  compare, cross, cooldown, risk-exit and close nodes together with
  risk-percent sizing and its notional ceiling.
