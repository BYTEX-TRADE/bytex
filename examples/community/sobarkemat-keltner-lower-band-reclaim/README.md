# Keltner lower-band reclaim below the middle line

A long-only mean-reversion entry written as a strategy document. It
buys the bar where the close climbs back above the lower band of a
Keltner channel (EMA 20, 2 x ATR 10), while the close is still below
the channel's middle line.

A close under the lower band means price has stretched more than two
ATRs away from its own EMA. On one-minute bars that is usually a fast
sell-off, not a new level the market has agreed on. Buying while it
is still falling is catching the sell-off mid-air, so this entry
waits. The reclaim bar is the tell: sellers pushed the close out of
the channel, and the next close back inside says the push failed.

The middle-line check is what keeps it a mean-reversion trade. If the
reclaim bar has already run past the EMA, most of the snap-back is
spent and the entry is just chasing. Below the middle there is still
the EMA itself, then the upper band, as room to travel into. And
because the band width comes from ATR, what counts as stretched
widens when the market moves fast and tightens when it is quiet.

The settings are the channel's ordinary ones (20, 2 x ATR 10), not
fitted to the sample below. The risk numbers match my other
community entries so the runs stay comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Close crosses above the Keltner lower band on that bar
    (`cond.cross`, judged on the bar close).
  - Close still below the Keltner middle line (EMA 20) on that bar.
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
  --document examples/community/sobarkemat-keltner-lower-band-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-keltner-lower-band-reclaim/backtest.json \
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

- 18 orders, 6 positions (6 closed, none open at the end)
- Win rate 16.7% (1 winner, 5 losers)
- Total PnL -177.81 USDT (-0.02%), all of it realized
- Commissions paid 157.75 USDT
- Max drawdown 213.47 USDT (0.02%), profit factor 0.28

A clear loss. Only one of the six reclaims travelled; the other five
were sell-offs that paused at the band and then kept going, and the
157.75 USDT of commissions is most of the final loss on its own. Six
trades is a small sample either way, but nothing in it argues for
loosening the band to trade more often, so the settings stay as they
ran.

The sample is synthetic one-minute data, so the numbers only show
the document validates, trades by its own rules, and accounts for
itself. They say nothing about live profitability, and this is not
investment advice. AI assistance was used to write and test this
entry; the run above is the one I reproduced locally before
submitting.
