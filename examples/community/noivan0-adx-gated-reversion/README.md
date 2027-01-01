# ADX-gated mean reversion

A long-only mean-reversion strategy (Engine v2 strategy document, no C#) that
only arms when the market is **not** trending strongly, buys a statistically
stretched dip only after price reclaims the lower Bollinger band, and refuses
entries whose expected traverse cannot clear trading fees.

This is an original combination of textbook mechanisms. It is structurally
different from the bundled examples: `ema-cross` follows a fast/slow EMA cross,
`breakout-retest` buys a range breakout, and `support-bounce` buys a hold above
range support. This entry instead gates on trend regime (ADX), stretch
(z-score + RSI), and a volatility/fee hurdle (band width), then triggers on a
band reclaim.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price candles
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated at bar close

## Entry conditions (all must hold)

1. **Regime gate** — ADX(14) < 25 (`adxCap`): mean reversion is disabled while
   a strong trend is in force, which is when fading a dip is most dangerous.
2. **Stretch** — z-score of close over 50 bars < -1.5 (`zEntry`) and
   RSI(14) < 40 (`rsiCap`): the dip is statistically extended, not routine noise.
3. **Volatility / fee hurdle** — Bollinger band width (20, 2),
   `(upper - lower) / middle`, must be between 0.005 (`widthFloor`) and 0.04
   (`widthCap`). Below the floor the band traverse is too small to clear the
   0.1% maker/taker fees; above the cap volatility is exploding and a "dip"
   is more likely a repricing.
4. **Reclaim trigger** — the close crosses back above the lower band
   (`cond.cross`, bar-close confirmed). The strategy never buys a falling
   close that is still below the band.

Entries are additionally gated by a 30-bar cooldown after a losing close
(`risk.cooldown`) and a daily realised-loss limit of 1% of balance
(`risk.dailyLoss`, UTC day).

## Exit conditions

- **Target**: the opposite (upper) Bollinger band (`risk.exit`, level target).
- **Stop**: 1.5 ATR(14) (`stopAtr`) below the lower band.
- **Trail**: stop moves to breakeven after +0.8R.
- **Time stop**: position is closed after 240 bars (4 hours) if neither the
  target nor the stop has been reached — a reversion that has not happened
  in 4 hours is treated as a failed thesis, not held indefinitely.

## Position sizing and risk rules

- Market buy, only when flat, one position at a time.
- Risk-percent sizing: 0.5% of balance (`riskPct`) at risk to the stop,
  capped at 10% of balance notional (`maxPercentOfBalance`).
- Post-loss cooldown (30 bars) and daily loss limit (1% of balance) as above.

## Backtest configuration and data

`backtest.json` runs the document on the SIM venue with starting balances of
1,000,000 USDT and 10 BTC, no parameter overrides (document defaults), and the
sample instrument's 0.1% maker / 0.1% taker fees.

The data is the repository's own deterministic synthetic sample catalog —
no external or subscription data is involved, and nothing here is a claim
about live-market profitability. Generator (seed 7, start price 50,000,
starting 2025-01-01T00:00:00Z, as in `examples/Bytex.Examples/TestData.cs`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

Engine commit used for the submitted result:
`9a6856b11a0cf7aad80eb03e0866953200437563`. .NET SDK 10.0.405.

## Reproduce the run

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/noivan0-adx-gated-reversion/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/noivan0-adx-gated-reversion/backtest.json \
  --output ./reports
```

The validator reports `valid (0 warnings)`. The backtest writes
`reports/noivan0-adx-gated-reversion/result.json`; the submitted `result.json`
is that file from the run below. A rerun reproduced identical orders, fills,
positions and currency figures (only wall-clock fields differ).

## Reported result (check these figures in `result.json`)

Period 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z, 20,000 one-minute bars.
All money figures are USDT unless stated.

| Figure | Value |
| --- | --- |
| Orders / fills | 87 / 185 |
| Positions (closed / open) | 29 (29 / 0), all long |
| Winners / losers / win rate | 9 / 20 / 31.0% |
| Starting balance | 1,000,000.00 USDT |
| Final account value | 996,714.49 USDT |
| Net PnL | -3,285.51 USDT (-0.33%) |
| Fees paid | 5,794.58 USDT |
| Maximum drawdown | 3,308.93 USDT (0.33%) |
| Profit factor | 0.48 |
| Expectancy | -113.29 USDT per position |

Honest read: on this synthetic random-walk sample the strategy **loses**
money, and fees (5,794.58 USDT) exceed the gross edge — the same failure mode
the bundled EMA-cross example shows on sample data. The entry is submitted as
a runnable, checkable original strategy with regime, stretch, fee-hurdle and
loss-limit guards, not as evidence of an edge. Anyone evaluating it should
rerun it on real archived data before drawing conclusions.

## AI use

AI tools were used to design the document graph and write this README; the
strategy was validated and backtested with the Engine commands above and the
submitted figures are from that actual run, reproduced on a second run.
