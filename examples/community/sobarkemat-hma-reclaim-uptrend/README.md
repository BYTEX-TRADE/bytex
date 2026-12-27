# HMA reclaim with rising slope in an uptrend

A long-only entry written as a strategy document. It buys on the bar
where the close crosses back above the Hull moving average (21),
while that average itself is still rising over the last five bars,
and only when the close sits above EMA(200).

A plain moving-average cross is mostly noise on one-minute bars.
Price wobbles across a flat average all day, and every wobble looks
like a signal if the cross is all you check. The slope condition is
what separates the entries I want from those: the HMA has to be
pointing up already, so the cross is price rejoining a rising
average after a pullback, not a coin flip around a flat line.

EMA(200) does the slower job. Above it, a reclaim reads as a dip
inside an uptrend ending. Below it, the same reclaim is usually a
bounce inside a fall, and those are the ones that keep going down
after you buy them.

I used the Hull average for the fast line instead of a plain EMA
because it turns with less lag, and the entry here is the reclaim
bar itself — a laggy average would report the reclaim after most of
the move back up had already happened. Period 21 and the five-bar
slope are ordinary settings, not fitted to the sample below; the
risk numbers match my other community entries so the runs stay
comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Close crosses above HMA(21) on the bar close.
  - HMA(21) slope over the last 5 bars is positive.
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
  --document examples/community/sobarkemat-hma-reclaim-uptrend/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-hma-reclaim-uptrend/backtest.json \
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

- 40 orders, 13 positions (12 closed, 1 still open at the end)
- Win rate 25.0% (3 winners, 9 losers)
- Total PnL -448.52 USDT (-0.04%), realized -440.59 USDT
- Commissions paid 344.92 USDT
- Max drawdown 457.00 USDT (0.05%), profit factor 0.33

That is a poor result and I am leaving it as it ran. The slope
filter did not save this from the usual one-minute problem: the
reclaim fires, the breakeven trail and the stop take turns closing
trades near entry, and 344.92 USDT of fees on 40 orders eats what
the three winners made. A slower bar or a wider target might suit
the idea better, but changing the settings after seeing this run
would just be fitting the sample, so the document stays as written.

The sample is synthetic one-minute data, so the numbers only show
the document validates, trades by its own rules, and accounts for
itself. They say nothing about live profitability, and this is not
investment advice. AI assistance was used to write and test this
entry; the run above is the one I reproduced locally before
submitting.
