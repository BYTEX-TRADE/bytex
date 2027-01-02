# Two sided trend breakout

A two sided 15 minute BTCUSDT trend breakout strategy document for the
Bytex engine, built for the community strategy track. It needs a margin
account and a perpetual style instrument because the short side sells
first, the included instrument.json defines the SIM BTCUSDT instrument as
a CryptoPerpetual for exactly that reason.

## Idea

My first version of this was long only, and it lost money in a window
where BTC fell hard, which taught me the obvious lesson. A breakout
system should follow the market in both directions instead of fighting
it. This version goes long when the close breaks above the 20 bar range
high while price is already above the 50 bar EMA, and short when the
close breaks below the 20 bar range low while price is below the EMA.
Both sides also need ADX above 15, so there is at least a weak trend
behind the break and the strategy sits out the deadest chop.

## Rules

- Market, BTCUSDT, 15 minute candles, long and short, one position at
  a time, margin account
- Long entry, close crosses above the 20 bar range high, close above
  EMA 50, ADX 14 above 15
- Short entry, close crosses below the 20 bar range low, close below
  EMA 50, ADX 14 above 15
- Stop, beyond the opposite side of the range with a half ATR buffer
- Target, 2R, and the stop trails to breakeven after 1R
- Time stop, 192 bars, roughly two days, so a dead trade does not sit
  forever
- Sizing, risk 1 percent of balance per trade, position capped at
  25 percent of balance so a tight stop cannot stake the whole account

## Run it

From the repository root, prepare the catalog first. The reported run
used OKX spot BTC-USDT 15 minute candles from the public history
candles endpoint, 12099 bars from 2026-08-12 18:45 UTC to 2026-12-16
19:15 UTC, exported to a CSV with columns
timestamp,open,high,low,close,volume and unix millisecond timestamps,
sha256 8cf739a7167375fe34a44d2e3e4de841bea5e61e116543ccbb7077068594b5da.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/Jlele12-two-sided-trend-breakout/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-15m-okx.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Jlele12-two-sided-trend-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Jlele12-two-sided-trend-breakout/backtest.json --output ./reports
```

The engine writes
`reports/jlele12-two-sided-trend-breakout/result.json`, the copy next
to this README is that file.

## Result

Engine commit a0e400c3438e29dd0839bca6b081491c097606b2, .NET SDK
10.0.405. The document validates with zero warnings against the
catalog. Starting balance 100000 USDT, maker and taker fees 0.1 percent
from the instrument definition.

Final account value 107772.85 USDT, total profit 8445.51 USDT or plus
8.45 percent including 672.66 USDT unrealized on one position still
open at the end, 110 positions with 109 closed, 42 winners and 67
losers, win rate 38.5 percent, 58 long and 52 short positions, maximum
drawdown 5103.01 USDT or 4.86 percent, profit factor 1.35, total
commissions 5522.09 USDT. Fees are still the biggest cost by far, the
edge per trade is small and 110 round trips at 0.1 percent each way
adds up fast.

As a robustness check I also ran the same configuration on each half of
the data on its own, starting from 100000 USDT each time with the
indicators warming up from scratch. The first half, 6049 bars while BTC
mostly rose, ended at 104292.44 USDT, plus 3.91 percent, 55 positions.
The second half, 6050 bars while BTC fell hard, ended at 104001.59
USDT, plus 4.65 percent, 55 positions. Neither half carries the other,
which is what I wanted from a two sided design. Neighbouring parameter
values, a longer or shorter time stop, a slightly higher or lower ADX
floor, a wider or narrower range, also stayed positive, so the result
does not hang on one magic setting. It is still one symbol and four
months of data, so I would not call the edge proven, just consistent
in this window.
