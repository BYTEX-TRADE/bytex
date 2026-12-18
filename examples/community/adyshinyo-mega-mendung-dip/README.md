# Mega Mendung dip — RSI dip inside an EMA uptrend

An original long-only JSON strategy document (no C#). The name is a nod to
*mega mendung*, the layered cloud motif of Cirebon, Indonesia: wait for the
cloud (a short-term dip) inside an otherwise clear sky (an intact uptrend),
instead of buying every dip or chasing every breakout.

## Idea

- **Market / input:** `SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Trend guard:** close must be above EMA(240). No longs against the trend.
- **Entry:** RSI(14) below 25 while the trend guard holds — a deep short-term
  dip inside an uptrend. Market buy, only when flat; phases prevent re-entry
  while a position is open.
- **Sizing:** fixed 0.25 BTC per trade (parameter `size`).
- **Risk / exit (`risk.exit`):** stop 2×ATR(14) below the fill price, target
  2R, trail to breakeven after +1R, time stop after 240 bars.
- **Parameters:** `trendEma=240`, `rsiPeriod=14`, `rsiDip=25`, `atrMult=2`,
  `size=0.25`. A looser first version (EMA 120, RSI < 35) traded 91 times and
  lost −2,321.75 USDT, almost entirely to fees; the stricter defaults above
  are the submitted ones. That comparison is reported, not hidden.

## Data (generated, reproducible)

The backtest uses the engine's own deterministic synthetic catalog — no
exchange data, nothing to redistribute:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000
```

That writes the SIM BTCUSDT instrument (maker/taker fee 0.1%) and 50,000
random-walk 1-minute bars from `TestData.RandomWalkBars` (seed 7, start price
50,000, start 2025-01-01T00:00:00Z). Same seed, same bars, same result.
**This is synthetic data: the figures below prove the document runs and the
accounting is reproducible, not that the strategy is profitable on a real
market.**

## Reproduce

From the repository root, engine commit `a0e400c`:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/adyshinyo-mega-mendung-dip/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/adyshinyo-mega-mendung-dip/backtest.json --output ./reports
```

Validation: `Mega Mendung dip (RSI dip in an EMA uptrend): valid (0 warnings)`.
The engine writes `reports/adyshinyo-mega-mendung-dip/result.json`; the
summary below is transcribed from that file; the full `result.json` (about 8 MB) is not committed here, so please re-run the commands above to regenerate it.

## Result (from `result.json`, USDT)

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01:00Z → 2025-02-04T17:20:00Z (50,000 bars) |
| Starting balance | 100,000.00 USDT, 0 BTC |
| Ending balance | 100,004.12 USDT |
| Net P&L | **+4.12 USDT (+0.00%)** — essentially breakeven |
| Orders / positions | 39 orders, 13 positions (13 closed, 0 open), 29 fills |
| Win rate | 53.8% (7 winners, 6 losers) |
| Fees paid | 986.53 USDT |
| Max drawdown | 644.51 USDT (0.64%) |
| Profit factor / expectancy | 1.00 / +0.32 USDT per position |

Honest read: on this synthetic series the strategy survives its fees and
nothing more. Fees (986.53 USDT) are ~240× the net profit, which is the real
lesson of the run — at 1-minute frequency with 0.1% taker fees, churn is the
enemy, and the strict RSI<25 / EMA240 filter is what keeps trade count (13 in
~35 days) low enough to break even. Anyone retargeting this document to a real
venue should re-run it on real archived data first and expect different
figures.

## AI disclosure

This strategy document, README and backtest were prepared with AI assistance
(Muse, Meta AI) and every command above was actually run; all figures come
from the engine's own `result.json`.
