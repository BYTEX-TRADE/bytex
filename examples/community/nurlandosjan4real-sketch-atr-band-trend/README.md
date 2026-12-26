# ATR-band trend pulse

An original long-only trend-following strategy document (Engine V2 format) with a
volatility gate: it only acts on an EMA crossover while volatility is in a tradeable
band — not so quiet that fees eat the move, not so wild that a fixed-percent stop
becomes meaningless.

## The idea

- **Trend signal.** EMA(12) crossing above EMA(48) on 1-minute bars is the entry
  trigger; crossing back below closes the position.
- **Volatility gate (the original part).** The normalised volatility
  `ATR(14) / EMA(48)` must sit inside **[0.0004, 0.003]** at the moment of the cross:
  - below `0.0004` the bars are nearly dead — a 1-minute trend signal there mostly
    manufactures fees;
  - above `0.003` the market is in a shock regime where a 1.5% stop is noise, so the
    strategy stands aside instead of shrinking size after the fact.
- **Risk rules.**
  - Position size: 10% of the free quote balance per entry, one position at a time
    (`onlyWhenFlat`).
  - Every position is protected by `risk.exit`: a stop 1.5% from the fill, a target
    at 2R, and a trail to breakeven once price reaches 1R.
  - A daily loss limit of 2% of the free balance (UTC day) blocks new entries for
    the rest of the day.
  - A downward EMA cross closes the position regardless of the protective orders.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (the Engine's sample instrument), spot,
  cash account.
- Candles: 1-minute, last price, provider series
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- Data: the Engine's seeded synthetic catalog — generated locally, no subscription,
  no redistribution question. See *Reproduce* below.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | The V2 strategy document (14 nodes: bars, two EMAs, ATR, ATR ratio, two band checks, two crosses, daily-loss gate, entry gate, order, close, protective exit). |
| `backtest.json` | Runnable backtest configuration: SIM cash venue, 1,000,000 USDT + 10 BTC starting balances, `ohlcPath` bar execution, catalog `./catalog` relative to the repository root. |
| `result.json` | The Engine's JSON result from the run below. |

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
# 1. Generate the exact input data (seeded random walk: seed 7, start 2025-01-01, 20,000 1m bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate the document (structure, semantics, and catalog context)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/nurlandosjan4real-sketch-atr-band-trend/strategy.json --catalog ./catalog
# -> ATR-band trend pulse: valid (0 warnings)

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/nurlandosjan4real-sketch-atr-band-trend/backtest.json --output ./reports
```

Engine commit used for the submitted result: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
(Engine 1.0.1). Rerunning the same commands reproduces the same orders, fills and
positions; only the run timestamps in `result.json` differ.

## Reported figures (from `result.json`, run `atr-band-trend-20k`)

Period 2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z (20,000 bars). All figures in USDT
unless stated.

| Figure | Value |
| --- | ---: |
| Orders | 894 |
| Positions | 222 (221 closed, 1 open at the end) |
| Win rate | 27.6% (61 winners / 160 losers) |
| Total PnL | −6,897.61653409 (−0.69%) |
| Realised PnL | −7,068.40345544 |
| Commissions | 44,113.44486847 |
| Max drawdown | 10,026.64101547 (1.00%) |
| Ending USDT cash | 893,611.4003962 |
| Ending BTC | 11.051027 (the still-open final position is held in BTC, which is why cash fell by more than the PnL) |

**Read the result honestly:** on this seeded *random-walk* series the strategy loses
0.69%, and commissions (44,113 USDT) are several times the gross loss — the data has
no persistent trend for a trend follower to harvest, and the 1-minute timeframe makes
fees the dominant term. The submission is the rule set, its validation and its
reproducibility, not a claim of profitability on synthetic data.

## Parameters

`fast` 12 · `slow` 48 · `atrPeriod` 14 · `minVol` 0.0004 · `maxVol` 0.003 ·
`sizePct` 10 (% of free balance) · `stopPct` 1.5 (% from fill) · `dailyLossPct` 2
(% of free balance). All are document parameters and can be swept with the Engine's
batch tooling.
