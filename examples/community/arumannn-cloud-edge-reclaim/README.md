# Cloud edge reclaim

Long-only strategy for Binance BTCUSDT spot on hourly bars, written as a
version 2 strategy document (`strategy.json`). No C#.

The idea is simple. The Ichimoku cloud marks where price has been balanced
over the last few days. When the close climbs back above the top of that
cloud, buyers have taken the level back. I only take that reclaim when the
short-term lines agree and ADX says the market is actually trending, because
in a sideways market price crosses the cloud edge over and over and each
cross costs fees.

## Rules

Entry, all on the same hourly close:

- Close crosses above the cloud top (`ind.ichimoku` with conversion 24,
  base 72, span B 144 — the classic 1:3:6 ratio scaled to hourly bars, so
  roughly one, three and six days).
- Conversion line is above the base line.
- ADX(14) is above 20.
- At least 24 bars have passed since the last position closed.

Exit:

- Stop under the cloud bottom, with a buffer of 0.5 × ATR(14).
- Target at 2R. The stop moves to breakeven once the trade is 1R ahead.
- Time stop after 240 bars (10 days) if neither level is hit.

Sizing is 20% of the balance per position, long only, one position at a
time. There is no averaging down and no short side.

## Backtest

Data is real Binance spot BTCUSDT hourly klines, January 2024 to
November 2026, 25,560 bars, from the public archive at
data.binance.vision. `fetch-data.py` downloads the 35 monthly archives,
checks each one against the SHA-256 Binance publishes beside it, and writes
`bars.csv`. The checksums from my run are in `data-checksums.txt`; the bars
themselves are not committed. Fees are 0.1% maker and taker, set in
`instrument.json`. Starting balance is 100,000 USDT in cash, no BTC.

Result from `result.json`, engine commit
`9a6856b11a0cf7aad80eb03e0866953200437563`, .NET SDK 10.0.405:

- 217 orders, 71 positions, all closed. 25 winners, 46 losers (35.2%).
- Ending balance 101,443.27 USDT, up 1,443.27 USDT (+1.44%).
- Commissions 3,002.93 USDT. Fees ate about two thirds of the gross gain.
- Max drawdown 9,846.59 USDT (8.85%), profit factor 1.07, Sharpe 0.13.

That is a thin edge over almost three years, and the drawdown is large next
to the return. I am not claiming this is a good live strategy. It is a
worked example of a cloud reclaim with its risk rules written down, and the
numbers above are what it actually did.

I also ran the neighbours of the main parameters on the same data, changing
one thing at a time through `parameterOverrides`. Returns are net of the
same fees:

| Variant | Positions | Return |
| --- | ---: | ---: |
| As submitted (24/72/144, ADX > 20, buffer 0.5 ATR) | 71 | +1.44% |
| ADX floor 15 | 86 | +2.66% |
| ADX floor 25 | 45 | +1.01% |
| Stop buffer 0.2 ATR | 73 | −0.90% |
| Stop buffer 1.0 ATR | 68 | −0.31% |
| Faster cloud 12/36/72 | 90 | −3.53% |
| Classic cloud 9/26/52 | 107 | −7.49% |

The faster clouds trade more and lose more, mostly to fees. The submitted
settings sit in the middle of that table rather than at its best cell, and
the table is here so a reviewer can see how much the result moves when a
parameter does.

## Reproduce it

From the repository root:

```sh
cd examples/community/arumannn-cloud-edge-reclaim
python3 fetch-data.py          # writes bars.csv and data-checksums.txt
cd ../../..
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-cloud \
  --file examples/community/arumannn-cloud-edge-reclaim/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-cloud \
  --file examples/community/arumannn-cloud-edge-reclaim/bars.csv \
  --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/arumannn-cloud-edge-reclaim/strategy.json \
  --catalog ./catalog-cloud
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/arumannn-cloud-edge-reclaim/backtest.json \
  --output ./reports
```

`documents validate` reports `Cloud edge reclaim: valid (0 warnings)`. The
backtest writes `reports/cloud-edge-reclaim/result.json`. I ran it twice and
got identical figures both times, apart from the run timestamps. The
figures to check are 217 orders, 71 closed positions, ending balance
101,443.27 USDT and max drawdown 9,846.59 USDT.

AI disclosure: an AI assistant drafted this document, the fetch script and
this README. The validation and backtest numbers above come from runs on my
machine and reproduce with the commands given.
