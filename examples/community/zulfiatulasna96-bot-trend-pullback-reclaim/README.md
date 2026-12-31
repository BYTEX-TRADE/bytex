# Trend pullback reclaim

Long-only pullback strategy for BTC/USDT on 15-minute bars, written as an
Engine version 2 strategy document (`strategy.json`). No C# required.

## Idea

Chasing a breakout means paying the highest price of the move. This strategy
does the opposite: it only trades when an uptrend is already established, waits
for a dip, and buys the reclaim.

- **Trend filter:** fast EMA (21) above slow EMA (55) on 15-minute bars.
- **Entry trigger:** a bar closes back above the fast EMA after dipping below
  it (`cond.cross`, confirmed at bar close).
- **Momentum cap:** RSI(14) must still be below 55 at entry, so the reclaim is
  bought early, not after momentum is already extended.
- **One position at a time** (`onlyWhenFlat`), sized by risk percent
  (default 0.5% of balance per trade).

## Risk rules

- Stop anchored below the 20-bar range low, offset by 1.5 × ATR(14).
- Target at 2R.
- Trail to breakeven after the position reaches 1R.
- Time stop after 240 bars (60 hours on 15-minute bars) so a stale position
  cannot sit open indefinitely.
- All five numbers (fast/slow EMA, RSI cap, ATR multiple, risk percent) are
  document parameters with bounded ranges, so a sweep can vary them without
  editing the graph.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` as shipped; retarget by editing the single
  `instruments` entry and the candle series in `backtest.json`.
- Timeframe: 15-minute bars, last price, provider source.

## Reproduce

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zulfiatulasna96-bot-trend-pullback-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zulfiatulasna96-bot-trend-pullback-reclaim/backtest.json --output ./reports
```

`backtest.json` expects a local catalog at `./catalog` holding
`bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider` bars, starts with
100,000 USDT cash on the SIM venue, and writes the Engine result to
`reports/trend-pullback-reclaim/result.json`. Copy that file next to this
README as `result.json` and quote fills, final account value (USDT), and
maximum drawdown from it so a reviewer can check the figures.

## AI use

This strategy document and README were drafted with AI assistance and checked
against the shipped example documents (`ema-cross`, `breakout-retest`,
`support-bounce`) for node types and port wiring. Validate and backtest it
before trusting any number.

## Reported run (2026-12-30)

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64. `documents validate` (also with `--catalog`):
**valid, 0 warnings**.

Data is **synthetic, not real market data**: 8,000 generated 15-minute
BTC/USDT bars, 2025-01-01 to 2025-03-25 UTC, random walk with sinusoidal
trend regimes (`drift = 0.0012*sin(i/600)`, close noise sigma 0.22%),
Python `random.seed(20261230)`, imported with
`catalog import-csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT
--candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider
--timestamp-format unix_ms` into `./catalog` (instrument from
`write-sample-catalog`). Starting balance 100,000 USDT on SIM; instrument
fees from the sample instrument (0.1% maker/taker).

Figures from `result.json` (check them there): 78 orders, 62 fills,
26 closed positions (18 winners, 8 losers, win rate 69.2%), final account
value **124,479.12 USDT** (+24.48%), maximum drawdown
**4,295.16 USDT (3.85%)**, fees 4,374.80 USDT, profit factor 4.43.
Because the input is generated trending data, these numbers only prove the
document runs end to end; they are not evidence of real-market performance.
