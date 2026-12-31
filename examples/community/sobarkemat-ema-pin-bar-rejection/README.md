# Bullish pin bar rejection above the EMA trend

A long-only entry written as a strategy document. It buys a bullish
pin bar — a bar that was sold well down and closed back near the top,
with most of its range in the lower wick — but only while the close
sits above the exponential moving average (50).

A pin bar is one bar arguing with itself, and that shape shows up
everywhere, including halfway down a slide, where the long wick is
just the first bounce that gets sold again on the next bars. Buying
every rejection wick means buying into falling markets as often as
into dips. The EMA check is what separates the two cases here. An
EMA weights the newest bars heaviest, unlike an SMA, so a close
above EMA(50) says the recent trend is still pointing up rather
than the average of the last hour being propped up by old bars. In
that setting the pin bar reads differently: a dip inside an uptrend
that buyers already rejected once, with the close back over the
average. The pattern itself uses the catalog node's own defaults
through `cond.pattern.pinBar` — lower wick at least 0.66 of the
bar's range, body at most 0.3 — so it has to be a clear rejection,
not any bar with a tail on it.

The settings are the ordinary ones — EMA 50, the pin bar defaults —
not fitted to the sample below. The risk numbers match my other
community entries so the runs stay comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Bullish pin bar: lower wick at least 0.66 of the bar's range,
    body at most 0.3 of the range.
  - Close above EMA(50) on that bar.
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
  --document examples/community/sobarkemat-ema-pin-bar-rejection/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-ema-pin-bar-rejection/backtest.json \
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

- 43 orders, 14 positions (13 closed, 1 still open at the end)
- Win rate 38.5% (5 winners, 8 losers)
- Total PnL -166.10 USDT (-0.02%), realized -159.13 USDT,
  unrealized -6.97 USDT on the open position
- Commissions paid 371.46 USDT
- Max drawdown 238.58 USDT (0.02%), profit factor 0.76

A losing run, and not a close one. The average winner (61.89 USDT)
was bigger than the average loser (50.85 USDT), but at five wins
against eight losses that gap was nowhere near enough, and the
371.46 USDT of commissions alone is more than twice the final
loss. One-minute pin bars above a rising average still get run over
often enough that the 2.5R target does not rescue the win rate. I
am leaving the settings as they ran rather than loosening the wick
ratio now that I have seen the outcome.

The sample is synthetic one-minute data, so the numbers only show
the document validates, trades by its own rules, and accounts for
itself. They say nothing about live profitability, and this is not
investment advice. AI assistance was used to write and test this
entry; the run above is the one I reproduced locally before
submitting.
