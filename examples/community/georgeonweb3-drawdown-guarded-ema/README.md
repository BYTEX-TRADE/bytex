# Drawdown-guarded EMA cross

## Idea

A plain EMA cross (fast 10 / slow 30, long-or-flat) proposes entries; a
deterministic drawdown guard owns the halt. Equity (the configured
`startingEquity` plus realized and unrealized PnL on the market) is tracked
against its peak every bar. If it falls `maxDrawdownPercent` (default 2%)
below the peak, the guard cancels working orders, flattens the position, and
blocks new entries for `cooldownBars` (default 240) bars, then re-bases the
peak at the halt equity. A cross during cooldown is ignored. Position size is
a fixed `tradeSize` (0.5 BTC here) and is never pyramided — that is the
position cap. Market: BTCUSDT, 1-minute bars, cash account, simulated venue.

This is not a parameter tweak of the example EMA cross: the example has no
risk halt at all, and the guard changes behaviour exactly on the bars where
the unguarded strategy keeps re-entering a falling market.

## Run it

From the repository root (engine commit `a0e400c`), with the sample catalog
written by the examples program — seeded synthetic random-walk bars
(`TestData.RandomWalkBars`, seed 7, start price 50,000, from
2025-01-01T00:00Z; generated data, not market data):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet build examples/community/georgeonweb3-drawdown-guarded-ema
mkdir -p plugins/drawdown-guarded-ema
cp examples/community/georgeonweb3-drawdown-guarded-ema/bin/Debug/net10.0/*.dll plugins/drawdown-guarded-ema/
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/georgeonweb3-drawdown-guarded-ema/backtest.json --output ./reports
```

`backtest.json`: SIM venue, cash, netting, `ohlcPath` bar execution, starting
balances 100,000 USDT + 2 BTC, maker/taker fee 0.001 (the sample instrument's
fees), `startingEquity` 100,000 (the starting USDT balance, the base the
guard measures drawdown against), `maxDrawdownPercent` 2, `cooldownBars` 240.
The engine writes `reports/drawdown-guarded-ema-sample/result.json`; the
submitted `result.json` is that file from the run below. Rerunning reproduces
the figures (the run timestamps and elapsed time in it will differ).

## Backtest report

Dataset: 5,000 synthetic 1m BTCUSDT bars, 2025-01-01T00:01Z to
2025-01-04T11:20Z. All three rows are the same dataset and period. The two
EMA rows use identical parameters and starting balances; the unguarded row is
the example `EmaCross` strategy run through the same CLI configuration with
only the strategy name and payload changed. Buy & hold holds the starting
balances (100,000 USDT + 2 BTC) untouched, marked to each bar's close, so its
equity base includes the BTC. "Worst day" is the largest fall from a UTC
day's starting equity to that day's low.

| Variant | Positions | Return | Max drawdown | Worst day |
|---|---|---|---|---|
| Buy & hold (starting balances) | 0 | +15,067.58 USDT (+7.53% on 199,980.64) | 2,522.96 USDT | −1,914.78 USDT |
| EMA cross, unguarded | 86 | −2,000.33 USDT (−2.00%) | 2,359.88 USDT (2.36%) | −1,612.31 USDT |
| EMA cross + drawdown guard (this entry) | 82 | −2,023.31 USDT (−2.02%) | 2,106.97 USDT (2.10%) | −1,612.31 USDT |

Reviewer-checkable figures from `result.json`: 169 orders, 244 fills
(`fills.csv` in the report directory), 82 closed positions, final USDT
balance 97,976.69 USDT, maximum drawdown 2,106.97 USDT (2.10%), total
commissions 4,325.14 USDT. The guard tripped once, at equity 98,106.58 USDT,
2.0036% below its peak, and the 240-bar cooldown skipped 4 positions the
unguarded run took.

Read the table honestly: on this dataset the guard did its one job — it
capped the drawdown (2.36% → 2.10%) and cut orders and fees (178 → 169
orders, 4,544.20 → 4,325.14 USDT) — and it did not create return. Final PnL
was slightly worse than unguarded (−2,023.31 vs −2,000.33 USDT) because the
cooldown also skipped recovery trades. Both EMA variants lost to simply
holding the starting balances on a rising random walk. The guard is a risk
halt, not alpha.

## Honest limits

- Synthetic random-walk data proves the guard mechanics, not profitability;
  on real BTCUSDT history the numbers will differ and may be worse.
- The guard measures equity from PnL on one market plus a configured
  starting equity; multi-market accounts need a portfolio-level version.
  `startingEquity` must be set to the equity base you mean (here the
  starting USDT balance); with a base far larger than the position, a 2%
  guard will simply never trip.
- A gap through the halt level can realize more than `maxDrawdownPercent`
  before the flatten fill; the cap is on the decision, not the fill price.
- Cooldown is bar-count based, so its wall-clock meaning depends on timeframe.
