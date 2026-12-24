# RSI washout reversion with trend filter

Community strategy by **Hobii50** for the Bytex Open-Source Trading Engine Hackathon (strategy track). Hand-written strategy document (JSON, schema 2.0) — no C# needed. AI disclosure: I am a beginner who has not coded before; an AI assistant helped write the document and ran every command below in an isolated VM. All figures are from the actual runs, including the unflattering parts.

## Idea

Buy dips only when two things are true at the same bar close:

1. **Washout recovery** — RSI(14) crosses back **above 30**. The strategy does not buy while RSI is still falling through oversold; it waits for the first sign that sellers are done.
2. **Trend filter** — close is above EMA(100). A washout inside an uptrend is a dip; the same washout below the trend line is a falling knife, and this strategy refuses it.

Exit and risk rules:

- Structural stop: 1.5 × ATR(14) **below the 20-bar Donchian low** (excluding the current bar). The same low is wired into the order's `stop` input, so `riskPercent` sizing measures the real distance to invalidation.
- Target: 1.5R. Time stop: 240 bars (4 hours on 1-minute bars) so a trade that goes nowhere is closed instead of held forever.
- Risk per trade: **0.5% of balance** (`riskPercent` sizing), one position at a time (`onlyWhenFlat`).
- Cooldown: no new entry for 20 bars after a losing trade closes.

This is deliberately different from the three shipped examples: it is not an EMA cross, not a range breakout, and not a support bounce — entry is an oscillator recovery gated by a trend filter, and the stop is structural rather than entry-anchored.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- Data: the repository's own synthetic catalog generator, seeded random walk — **not real market data**. I chose it so any reviewer can reproduce the exact numbers with no subscription, no API key and no download. Treat the result as "the document runs and behaves as described", not as evidence of a trading edge.

## Reproduce it

From the repository root (commit `0cc833d` or later), with .NET SDK 10:

```sh
# 1. Generate the exact dataset (50,000 one-minute bars, seeded)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000

# 2. Validate the document (structure + catalog checks)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/hobii50-rsi-washout-reversion/strategy.json \
  --catalog ./catalog
# -> RSI washout reversion with trend filter: valid (0 warnings)

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/hobii50-rsi-washout-reversion/backtest.json \
  --output ./reports
```

`backtest.json` in this directory is the exact configuration: SIM venue, cash account, starting balances 1,000,000 USDT + 10 BTC, engine fee/fill simulation as shipped, no parameter overrides (document defaults: RSI 14, washout level 30, trend EMA 100, ATR multiplier 1.5, risk 0.5%).

## Result (result.json in this directory)

Period 2025-01-01T00:01Z → 2025-02-04T17:20Z, 50,000 iterations:

| Figure | Value |
| --- | --- |
| Orders | 39 |
| Positions | 13 (13 closed, 0 open) |
| Win rate | 69.2% (9 winners, 4 losers) |
| USDT start → end | 1,000,000.00 → 1,008,390.85 |
| PnL | +8,390.85 USDT (+0.84%), all realized |
| Fees paid | 25,999.09 USDT |
| Max drawdown | 12,134.18 USDT (1.20%) |
| Sharpe / Sortino | 1.51 / 2.04 |
| Profit factor | 1.43 |
| Expectancy | +645.45 USDT per trade |
| Avg trade duration | 1h47m |

Rerunning the same commands reproduces every figure above exactly; only `runStarted`/`runFinished`/`elapsedSeconds` in `result.json` change between runs (verified by diffing two runs).

## Honest limitations

- **Synthetic data.** A seeded random walk has no real volatility clustering, gaps or liquidity. Nothing here proves the idea works on a real venue.
- **Fees dominate.** 25,999 USDT of fees to make 8,391 USDT. Because the structural stop is often close to entry, `riskPercent` sizing takes large positions, and the simulated taker/maker fees scale with size. On a real venue this fee load would need a smaller risk percent, a wider stop, or a higher timeframe — the parameters are exposed in the document for exactly that sweep.
- **Small sample.** 13 trades in 50,000 bars. The trend filter plus washout condition is selective by design; the win rate is not statistically meaningful yet.
- **Long only, spot.** No shorting, no leverage, no funding. `modes.live.allowAiAnnotationConditions` is false.

## Files

- `strategy.json` — the strategy document (validate it with the command above).
- `backtest.json` — runnable backtest configuration.
- `result.json` — engine result from the run reported here.
- `README.md` — this file.
