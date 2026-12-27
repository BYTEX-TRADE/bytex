# Trend dip reclaim

Long-only community strategy for the Bytex DoraHacks hackathon (strategy track).
It buys a statistically stretched dip **only while the larger trend is up**, and
only inside a deep-stretch band — it never catches a falling knife and
never trades against the trend.

## Idea

Mean-reversion entries fail most often for two reasons: the "dip" is actually
the start of a downtrend, and the entry fires while price is still falling.
This strategy guards both:

1. **Trend guard** — the close must be above EMA(200) and the EMA's 30-bar
   slope must be positive, so dips are only bought inside an uptrend.
2. **Deep-stretch band** — the 120-bar z-score of the close must sit between
   −3 and −1.2: stretched enough to be a real dip, not so stretched that the
   move is a collapse. (An earlier cross-based trigger never fired against a
   pinned level in the Engine; the band is the shipped trigger.)
3. **Momentum cap** — RSI(14) must be below 50, so the entry is not chasing a
   move that has already run.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (the document retargets to a live BTCUSDT market by
  changing one `marketKey`).
- Bars: 1-minute candles, evaluated at bar close.

## Entry and exit

- **Entry:** market buy when all conditions hold on the same bar close
  (z-score in (−3, −1.2), close above EMA(200), EMA slope > 0, RSI(14) < 50).
  One position at a time (`onlyWhenFlat`).
- **Stop:** under the 60-bar range low, minus a 0.5 × ATR(14) buffer.
- **Target:** 1.8R.
- **Trail:** stop moves to breakeven after +1R.
- **Time stop:** 240 bars.

## Position sizing and risk rules

- `riskPercent` sizing: 0.25% of balance at risk to the stop, capped at 2% of
  balance notional (the cap is what keeps fees from dominating on 1-minute bars).
- Long only, spot, no leverage, no averaging down, no re-entry while a
  position is open.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | Engine version 2 strategy document. |
| `backtest.json` | Runnable Engine backtest configuration (SIM venue, 100,000 USDT start, sample catalog). documentPath points to examples/community/yudiprtma-trend-dip-reclaim/strategy.json. |
| `simulate.py` + `simulation-result.json` | Independent Python simulation of the same rules on a seeded synthetic series, included as a logic check. This is **not** the Engine result. |
| `result.json` | Engine result from the run below, committed as produced. |

## Reproduce

From the repository root, with a .NET 10 SDK:

```sh
# 1. Validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/yudiprtma-trend-dip-reclaim/strategy.json

# 2. Build the deterministic sample catalog (20,000 bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 3. Run the backtest; the Engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/yudiprtma-trend-dip-reclaim/backtest.json \
  --output ./reports
```

Engine result on the seeded 20,000-bar sample catalog (commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405, document
validates with 0 warnings): 126 orders, 42 closed positions, win rate 28.6%
(12 winners / 30 losers), final account value **99,847.52 USDT** from
100,000 USDT (PnL −152.48 USDT, −0.15%), fees 168.01 USDT, maximum drawdown
163.29 USDT (0.16%). Gross PnL before fees is roughly flat; on this synthetic
1-minute series the strategy does not cover its fees. That is the honest
result — no profitability is claimed. Rerunning the commands above reproduces
these figures (the sample catalog is seeded and deterministic).

## Independent logic check (already run)

`simulate.py` re-implements the rules above in plain Python and runs them on a
20,000-bar seeded synthetic series (seed 20261227, uptrend/range/downtrend
regime blocks, 0.05% fee per side). Result: 30 trades, 10 winners (33.3%),
net +13.47 USDT on 100,000 USDT, max drawdown 1,071.72 USDT, exits
20 stop / 10 target / 0 time. That is a logic sanity check on synthetic data,
not a profitability claim and not the Engine backtest.

## AI disclosure

AI tools were used to draft the strategy document, this README and the Python
simulation. Every number above comes from runs actually executed; `result.json`
is the Engine's own output from the backtest command above.
