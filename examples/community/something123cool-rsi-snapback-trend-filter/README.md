# RSI snap-back with trend filter

A textbook long-only mean-reversion strategy as a Bytex strategy document
(JSON, no C#). It is deliberately simple and uses only classic, published
ideas — nothing proprietary.

## Idea

Dip-buying only works when the dip is a pullback inside an uptrend, not the
start of a downtrend. So the strategy waits for three things at once:

1. **Oversold first.** RSI(14) has traded below 30. A latch (`flow.latch`)
   remembers that this happened; the setup expires if RSI runs above 55
   before an entry.
2. **Recovery, not falling knife.** Entry fires on the first bar where RSI
   is back above 30 — the stretch has started to unwind.
3. **Trend filter.** Price must still be above its 100-bar EMA, so the dip
   is a pullback in an uptrend rather than a falling market.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (the sample catalog instrument; retarget by
  editing the one `instruments` entry).
- Bars: 1-minute, last price, provider source — matches the sample catalog
  written by `write-sample-catalog`.

## Entry and exit rules

- **Entry:** market buy when the latch is armed, RSI > 30, close > EMA(100),
  and the cooldown is clear. One position at a time (`onlyWhenFlat`, plus
  entry/manage phases).
- **Size:** 10% of balance per trade (`percentOfBalance`).
- **Stop:** 1.5 × ATR(14) below the fill (`risk.exit`, entry anchor).
- **Target:** 1.5R (1.5× the entry-to-stop distance).
- **Time stop:** 240 bars.
- **Cooldown:** no new entry for 60 bars after a losing close.

All thresholds are document parameters (`rsiPeriod`, `oversold`,
`trendPeriod`, `atrMult`, `sizePct`) and can be swept without editing nodes.

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
# 1. Deterministic synthetic catalog (20,000 one-minute bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate the document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/something123cool-rsi-snapback-trend-filter/strategy.json \
  --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/something123cool-rsi-snapback-trend-filter/backtest.json \
  --output ./reports
```

Starting balances are 1,000,000 USDT and 10 BTC on the SIM cash venue; fees
and fills are the simulated venue defaults. The engine writes
`reports/<run-id>/result.json`; the submitted `result.json` is that file from
the run below, and rerunning the commands above should reproduce its figures
exactly (the sample catalog is deterministic).

## Result

Engine run on 2026-12-25 (Ubuntu 24.04.5 LTS x86_64, .NET SDK 10.0.405,
repository commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`), using exactly
the commands above. `documents validate` reported:
`RSI snap-back with trend filter: valid (0 warnings)`.

Backtest summary, verbatim from the engine:

```
Backtest rsi-snapback-trend-filter (BACKTESTER-001)
  Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-14T21:20:00.0000000Z
  Iterations:  20000 in 2.673s
  Orders:      39   Positions: 13 (closed 13, open 0)
  Win rate:    46.2 %   Winners: 6   Losers: 7   Avg duration: 00:20:18.4615384
  [USDT] start 1,000,000.00  end 998,177.21579856  pnl -1,822.78420144 (-0.18%)  realized -1,822.78420144  unrealized 0.00  fees 2,599.30718679
           max drawdown 2,113.55624655 (0.21%)  sharpe -8.21  sortino -7.58  profit factor 0.31  expectancy -140.21
  [BTC] start 10.00  end 10.00  pnl 0.00 (0.00%)  realized 0.00  unrealized 0.00  fees 0.00
```

The committed `result.json` is the engine's own output file from this run.
As expected on synthetic random-walk data, the strategy loses to fees
(2,599.31 USDT of fees against a -1,822.78 USDT result); parameters were
not tuned against this data.

## Notes and limits

- This is a teaching example of a classic setup, not a claim of edge. On
  random-walk-like data it loses to fees, like most mean-reversion rules;
  the point is a clean, checkable document that exercises the latch,
  compare, cooldown and ATR-exit nodes together.
- Long only, spot-style sizing; no shorting, no leverage.
- Drafted with AI assistance; the document was structurally checked and
  the logic sanity-tested locally before the engine run reported above.
