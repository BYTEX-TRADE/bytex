# MACD signal cross below zero in an uptrend

A long-only entry written as a strategy document. It buys on the bar
where the MACD line (12/26/9) crosses above its signal line, but only
while MACD itself is still below zero and the close sits above
EMA(200).

The below-zero part is the whole point. A MACD cross that happens
above zero is usually confirmation of a move that already ran — you
are buying after momentum stretched. The same cross below zero is
earlier and less comfortable: momentum is only just turning up out of
a pullback. That early version is only worth taking when the longer
trend agrees, which is what EMA(200) is for. Without it, "MACD below
zero" mostly means downtrend, and buying signal crosses in a
downtrend is how you catch every dead-cat bounce on the way down.
With the close above EMA(200), below zero reads as a dip inside an
uptrend instead.

I kept the MACD settings at the textbook 12/26/9. Nothing here was
tuned against the sample below; the only numbers I picked are the
risk ones (stop, target, cooldown), and those match my other
community entries so the runs stay comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - MACD line crosses above its signal line on the bar close.
  - MACD line still below zero at that bar.
  - Close above EMA(200).
- Size: fixed 0.25 BTC per trade.
- Exit, managed by `risk.exit` from the fill:
  - Stop 2 x ATR(14) below entry.
  - Target at 2.5R.
  - Once the trade is 1R in profit, the stop moves to breakeven.
  - Time stop after 480 bars.

## Reproduce the backtest

From the repository root, at commit `a0e400c`:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sobarkemat-macd-cross-below-zero/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-macd-cross-below-zero/backtest.json \
  --output ./reports
```

The catalog is the engine's own synthetic sample data: 5,000
one-minute BTCUSDT bars from `write-sample-catalog`, starting
balances 1,000,000 USDT and 10 BTC, cash account on the SIM venue,
default simulated fees and fills. No account, key, or downloaded
data needed.

## Result

`result.json` is the engine output from exactly that run (5,000
iterations). Figures a reviewer can check (USDT unless stated):

- 33 orders, 11 positions, all 11 closed
- Win rate 45.5% (5 winners, 6 losers)
- Realized and total PnL +19.07 USDT (0.00%)
- Commissions paid 292.26 USDT
- Max drawdown 205.59 USDT (0.02%), profit factor 1.07

Barely above water, and the fee line tells the real story: 292.26
USDT of commissions to net 19.07 at 0.25 BTC a trade on 1-minute
bars. The gross edge on this sample was real but thin, and the
breakeven trail did a lot of the work — several trades exited at
exactly entry after reaching 1R. Eleven trades on synthetic data
prove nothing about the idea either way; the run shows the document
validates, trades by its own rules, and accounts for itself. It says
nothing about live profitability, and this is not investment advice.
