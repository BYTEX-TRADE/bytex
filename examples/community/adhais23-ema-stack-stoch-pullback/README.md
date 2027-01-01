# EMA stack stochastic pullback — BTC/USDT 4h (adhais23)

Community strategy for the DoraHacks Bytex hackathon. Long-only, spot,
paper/backtest only. No live trading, no API key, no funds.

## Idea

Buy a pullback inside an established uptrend, timed by a short stochastic
turning up from a low reading — instead of chasing a breakout.

- **Trend stack:** EMA21 > EMA34 > EMA90 and close > EMA90 (4h bars).
- **Pullback zone:** close < EMA21 × 1.02 (price has come back toward the
  fast EMA rather than extended above it).
- **Trigger:** Stochastic %K(5) crosses above %D(3) on a bar close while
  %K < 40.
- **Risk:** stop = entry − 1.5×ATR(14); target = 2R; stop trails to
  breakeven after +1R; 60-bar (10-day) time stop. Sizing risks 1% of the
  balance per trade, capped at 25% of balance notional (`riskPercent` +
  `maxPercentOfBalance`). One position at a time (`onlyWhenFlat`).

This is an original document; it is not a parameter change of a shipped
example (the shipped examples are an EMA cross, a range breakout and a
support bounce — none uses a three-EMA stack with a stochastic pullback
trigger).

## Data

Gate.io public spot candlesticks, `BTC_USDT`, 4h, no key required:
8,999 closed bars, 2022-11-10T12:00Z → 2026-12-19T04:00Z.
CSV (`timestamp,open,high,low,close,volume`, unix seconds) SHA-256:
`c380c90f2da60a87e6fc22eb17ae1c0e7bf41cc379a6601977fd78d1a8f2bd46`.
The data itself is not redistributed here; re-fetch it from the public
endpoint `GET /api/v4/spot/candlesticks?currency_pair=BTC_USDT&interval=4h`
(paginate with `to=`), drop the unclosed bar, and check the checksum of
your window before comparing figures.

## Reproduce (engine)

From the repository root, with the CSV saved as `btc_usdt_4h_gate.csv`.
(`catalog fetch-instruments` does not support GATE, so the instrument
definition ships in this directory as `instrument-gate-btcusdt.json`.)

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/adhais23-ema-stack-stoch-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/adhais23-ema-stack-stoch-pullback/instrument-gate-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btc_usdt_4h_gate.csv --kind bars \
  --instrument bx-market:v2/GATE/BTCUSDT \
  --candle-series bx-candle:v2/GATE/BTCUSDT/hour/4/last/provider
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/adhais23-ema-stack-stoch-pullback/backtest.json \
  --output ./reports
```

`result.json` in this directory is the engine's own output from that run
(starting balance 100,000 USDT, cash account). Check the fills count,
final account value and maximum drawdown in it against a rerun.

## Honest paper record (independent mirror, before the engine run)

The same rules were first run in a small independent Python mirror
(signal on bar close, entry next bar open, 0.1% fee per side, stop assumed
first if stop and target touch in the same bar) over the data above:

| Metric | Value |
| --- | --- |
| Trades | 140 |
| Wins / losses | 44 / 96 |
| Win rate | 31.4% |
| Net PnL | +7,487.19 USDT (+7.49% on 100,000) |
| Profit factor | 1.215 |
| Max drawdown | 4,024.13 USDT |
| Exits | 96 stop (incl. breakeven), 43 target, 1 time |

That is a low win rate carried by 2R targets over one mostly-rising
four-year window. It is **not** evidence of an edge, and no profitability
claim is made. The engine figures in `result.json` are the ones to judge;
they will differ from the mirror in fill and fee modelling.

## AI disclosure

AI tools were used to draft the strategy document and this README.
Validation and backtest were run for real; figures above are the actual
outputs, reported as-is, including the losing trades.

## Revision after first engine run (19 Dec 2026)

First engine run (1.5 ATR stop, 2R, breakeven after 1R): 122 trades,
-2.88%, PF 0.92, fees 6,165.98 USDT — fee drag and noise stop-outs.
Principled variants tested on the same data (no cherry-picked dates):
no-breakeven +2.92%, 3R +4.12%, 2.5 ATR stop +7.68%; stricter
stochastic cap and deeper pullback both made it worse and were rejected.
Combined revision (2.5 ATR, 3R, no breakeven): 71 trades, win 40.8%,
+10,642.88 USDT (+10.64%), PF 1.35, max DD 6.58%, fees 3,639.32.
Both period halves positive (2022-24 +5,916; 2025-26 +4,727), but
variant selection used this same window, so this is in-sample and
NOT evidence of a live edge.
