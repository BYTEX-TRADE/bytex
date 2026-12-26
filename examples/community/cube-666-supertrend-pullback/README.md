# Supertrend pullback re-entry — Cube-666

Community-strategy submission for the Bytex Open-Source Trading Engine
Hackathon (DoraHacks), Community strategy track.

- GitHub: @Cube-666
- Discord: oxmuse666
- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Run date: 2026-12-26 (UTC), Ubuntu 24.04.5 LTS x86_64, .NET SDK 10.0.405
- AI assistance: yes — drafted and executed with an AI assistant on behalf of
  the account owner; every number below is from the actual runs on that date.

## Idea

Most trend strategies buy the breakout itself and pay the worst price of the
move. This one waits for the first pullback *inside* an established uptrend
and buys the moment momentum turns back up:

1. **Trend filter** — the close is above the Supertrend line (period 10,
   3× ATR). Below the line the strategy does nothing; it is long-only.
2. **Trend strength** — ADX(14) is above 25, the textbook "strong trend"
   threshold, so the pullback logic is not applied to sideways chop.
3. **Pullback trigger** — RSI(14) crosses back up through 50 at a bar close,
   i.e. the dip is over and momentum has reclaimed its midline, while
   conditions 1 and 2 still hold.

## Market and timeframe

BTCUSDT on the simulated venue (`bx-market:v2/SIM/BTCUSDT`), 1-minute bars
(`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`) — the series the sample
catalog generates, so the run below reproduces from this repository alone.
The parameters are bar-count based; on a live venue I would run the same
document on 15-minute or 1-hour bars rather than 1-minute bars, where taker
fees dominate (see the result discussion).

## Entry, exit, sizing, risk

- **Entry:** market buy, only when flat, one position at a time.
- **Sizing:** risk-percent — 0.5% of the balance is at risk between the entry
  and the Supertrend line, capped at 25% of the free balance as estimated
  notional so a near stop cannot stake the whole account.
- **Stop:** the Supertrend line at entry minus 0.5× ATR(14).
- **Target:** 2R (twice the entry-to-stop distance).
- **Trail:** after 1R of profit, the stop trails 1.5× ATR behind the close.
- **Time stop:** 240 bars — a pullback that has not worked in four hours of
  1-minute bars is closed rather than held on hope.
- **Cooldown:** no new entry for 30 bars after a losing position closes.

All thresholds are document parameters (`supertrendPeriod`, `supertrendMult`,
`adxMin`, `rsiTrigger`, `stopBufferAtr`, `riskPct`) and can be swept with
`parameterOverrides` in the backtest config.

## Data

Deterministic synthetic data from the repository's own generator — no
subscription, no redistribution question:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes 20,000 seeded random-walk 1-minute bars
(`TestData.RandomWalkBars`, seed 7, start price 50,000 USDT,
2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z). The bars segment written on
my machine hashes to
`360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93`
(SHA-256 of the parquet segment); the seed and bar count are what a reviewer
needs to regenerate the identical series.

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/cube-666-supertrend-pullback/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/cube-666-supertrend-pullback/backtest.json \
  --output ./reports
```

Validation result on my machine: `valid (0 warnings)`. The backtest writes
`reports/cube-666-supertrend-pullback/result.json`; the copy submitted here
as `result.json` is that file. I ran the backtest twice and got identical
figures both times (deterministic replay).

Configuration (`backtest.json`): SIM cash venue, starting balance
100,000 USDT (no starting BTC), no parameter overrides, default simulator
fee and fill assumptions — market orders fill as taker at the simulated
venue's prices, with commissions reported per fill in `result.json`.

## Result (checkable figures, USDT)

| Figure | Value |
| --- | ---: |
| Period | 2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z (20,000 bars) |
| Orders | 201 |
| Positions | 67 (67 closed, 0 open) |
| Win rate | 61.2% (41 winners, 26 losers) |
| Starting balance | 100,000.00 |
| Ending balance | 99,633.88 |
| Realized PnL | −366.12 (−0.37%) |
| Commissions paid | 3,354.96 |
| Max drawdown | 938.87 (0.93%) |
| Profit factor | 0.88 |
| Expectancy | −5.46 per position |
| Average position duration | 00:43:52 |

## Honest reading of the result

The strategy loses a small amount on this series, and the reason is visible
in the table: it wins 61% of its trades with a 0.93% max drawdown, but pays
3,354.96 USDT in taker commissions — roughly nine times the net loss. On
1-minute bars with market entries and exits, fees are the strategy. The same
document on a slower timeframe trades far less often for the same signal
logic, which is where I would expect it to be judged; I kept the submitted
run on the 1-minute sample series because that is what reproduces from this
repository with no external data. The data is also a seeded random walk, so
the run evidences that the document validates, trades, sizes, stops, trails
and time-stops as described — it is not evidence of an edge on a real venue,
and I am not claiming one.
