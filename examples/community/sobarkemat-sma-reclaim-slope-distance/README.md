# SMA reclaim with rising slope and distance room

A long-only entry written as a strategy document. It buys on the bar
where the close crosses back above the simple moving average (50),
only while that average itself is still rising over the last 20
bars, and only while the close is no more than 0.5 percent above
the average it just crossed.

An SMA weights every bar in the window the same, so reclaiming a
50-bar SMA is a blunt event: price has to get back over the plain
mean of the last 50 closes, old bars and all. That bluntness cuts
both ways. On its own the cross also fires when the average is
rolling over and price is only bouncing up into a falling mean.
The slope check is there for that case, and it is measured on the
SMA itself, not on price — percent per bar over 20 bars, through
the `ind.slope` node. A rising mean means the window as a whole is
still climbing even though the last few bars dipped under it. The
distance check, through `ind.distance` in percent, caps how far
above the mean the cross may land. A close that jumps more than
0.5 percent over the SMA in one bar is not a reclaim, it is a jump,
and entering there means chasing it with the stop sitting far
below. Under the cap the entry stays near the mean, which is the
level the trade is actually betting on.

The settings are the ordinary ones — SMA 50, slope over 20 bars, a
0.5 percent distance cap — not fitted to the sample below. The
risk numbers match my other community entries so the runs stay
comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Close crosses above SMA(50) on the bar close.
  - Slope of SMA(50) over 20 bars is above zero (percent per bar).
  - Distance from close to SMA(50) is below +0.5 percent.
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
  --document examples/community/sobarkemat-sma-reclaim-slope-distance/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-sma-reclaim-slope-distance/backtest.json \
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

- 39 orders, 13 positions (13 closed, 0 still open at the end)
- Win rate 46.2% (6 winners, 7 losers)
- Total PnL +131.59 USDT (+0.01%), realized +131.59 USDT
- Commissions paid 345.90 USDT
- Max drawdown 226.82 USDT (0.02%), profit factor 1.49

A small positive run this time. Fewer than half the trades won,
but the average winner (67.14 USDT) was well clear of the average
loser (38.75 USDT), and that gap covered 345.90 USDT of fees with
131.59 to spare. I would not read much into the sign — 13 trades
on synthetic one-minute data is a thin sample either way, and I am
leaving the settings as they ran rather than nudging them now that
I have seen the outcome.

The sample is synthetic one-minute data, so the numbers only show
the document validates, trades by its own rules, and accounts for
itself. They say nothing about live profitability, and this is not
investment advice. AI assistance was used to write and test this
entry; the run above is the one I reproduced locally before
submitting.
