# Squeeze release momentum

A long-only community strategy document for the Bytex engine. It buys
volatility expansion only when a trend and money flow agree, instead of
chasing every band break.

## Idea

A close through the upper Bollinger band means volatility is expanding, but
on its own it fires constantly in sideways markets. This strategy adds two
independent filters before it acts:

- **Trend**: ADX(14) above 20, so the market is actually trending.
- **Money flow**: MFI(14) between 50 and 80 — volume-weighted buying is
  present, but not yet exhausted.

## Market and timeframe

- Instrument: BTCUSDT (SIM venue in the shipped config; retarget the
  `marketKey` to run it elsewhere).
- Candles: 60-minute bars (`step: 60, aggregation: minute`).

## Entry and exit

- **Entry**: bar close crosses above the upper Bollinger band
  (period 20, k = 2), ADX > 20, 50 < MFI < 80. Market order, only when flat.
- **Stop**: band middle minus 0.5 × ATR(14) (`risk.exit`, level anchor).
- **Target**: 2R. **Trail**: stop moves to breakeven after +1R.
- **Time stop**: 48 bars.

## Position sizing and risk

- Risk-based sizing: 0.5% of balance risked to the stop per trade
  (`riskPercent`), with a hard ceiling of 25% of balance notional
  (`maxPercentOfBalance`), so a near stop cannot stake the account.
- One position at a time (`onlyWhenFlat`, phase machine returns to entry
  only after the position closes). Long only; no leverage.

## Run it

From the repository root, after copying this directory to
`examples/community/www-1122-squeeze-release/`:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/www-1122-squeeze-release/strategy.json

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/www-1122-squeeze-release/backtest.json \
  --output ./reports
```

The backtest config expects a local catalog at `./catalog` with SIM BTCUSDT
60-minute bars; prepare it as described in the repository data guide, or
point `catalogPath` at your own catalog.

## Evidence in this directory

`result.json` is from `backtest.py`, an independent Python replica of the
same rules (next-bar-open fills, 0.1% fee per side), run on Kraken public
XBTUSD 60-minute OHLC (`kraken.json`, 720 bars, 2026-11-20 to 2026-12-20,
no API keys). It is **not** the engine's own result file — replace it with
`reports/<run-id>/result.json` from the engine run above before submitting,
and update the figures below.

Replica figures a reviewer can check by rerunning
`python3 backtest.py kraken.json`:

| Figure | Value |
| --- | --- |
| Starting balance | 100,000 USD |
| Ending balance | 99,231.53 USD |
| Net PnL | −768.47 USD (−0.77%) |
| Trades | 8 (1 winner, 12.5% win rate) |
| Max drawdown | 1,402.12 USD |

Honest read: the sample month was a downtrend and long breakouts mostly
failed; the risk rules kept the loss under 1% of balance. The strategy is
submitted as a reproducible, risk-capped momentum document, not as a
profit claim. Parameters (`bbPeriod`, `bbK`, `adxFloor`, `mfiFloor`,
`mfiCap`, `riskPct`) are exposed for sweeps.

## AI disclosure

Written with AI assistance; the replica backtest above was actually run and
its output is included as-is.
