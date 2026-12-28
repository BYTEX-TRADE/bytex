# DEMA reclaim in a Supertrend uptrend with CMO room

A long-only entry written as a strategy document. It buys on the bar
where the close crosses back above the double exponential moving
average (21), only while Supertrend (10, 3) is pointing up, and only
while the Chande momentum oscillator (14) sits between 0 and 50.

The three conditions are meant to disagree in a useful way. The DEMA
reclaim is the timing: price was below a fast, low-lag average and
has just taken it back. On its own that fires constantly on
one-minute bars, including every bounce inside a fall. Supertrend is
the slower regime check — an ATR band that only flips when price
closes through it — so a reclaim inside a downtrend does not count.
CMO is the room check. Above zero means most of the recent movement
already went up, so the reclaim is not fighting the last fourteen
bars. Below 50 means that movement has not already run to the
stretched end of the scale, where a fresh entry is mostly chasing a
move that already happened.

I used DEMA rather than a plain EMA for the fast line because the
entry is the reclaim bar itself, and a laggy average reports that
bar after most of the move back up is over. The periods and the CMO
band are ordinary settings, not fitted to the sample below; the risk
numbers match my other community entries so the runs stay
comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Close crosses above DEMA(21) on the bar close.
  - Supertrend(10, 3) direction is up.
  - CMO(14) is above 0 and below 50.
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
  --document examples/community/sobarkemat-dema-reclaim-supertrend-cmo/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-dema-reclaim-supertrend-cmo/backtest.json \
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

- 43 orders, 14 positions (14 closed, 0 still open at the end)
- Win rate 28.6% (4 winners, 10 losers)
- Total PnL -415.77 USDT (-0.04%), realized -415.77 USDT
- Commissions paid 371.67 USDT
- Max drawdown 433.82 USDT (0.04%), profit factor 0.33

That is a poor result and I am leaving it as it ran. The regime and
room filters did not fix the usual one-minute problem: entries fire,
the breakeven trail and the stop take turns closing trades near
entry, and 371.67 USDT of fees on 43 orders eats what the four
winners made. A slower bar might suit the idea better, but changing
the settings after seeing this run would just be fitting the sample,
so the document stays as written.

The sample is synthetic one-minute data, so the numbers only show
the document validates, trades by its own rules, and accounts for
itself. They say nothing about live profitability, and this is not
investment advice. AI assistance was used to write and test this
entry; the run above is the one I reproduced locally before
submitting.
