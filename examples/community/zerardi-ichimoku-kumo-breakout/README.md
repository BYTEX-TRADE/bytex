# Ichimoku kumo breakout with ADX gate

Long-only trend strategy as a version 2 strategy document (`strategy.json`),
written for the SIM BTCUSDT one-minute series and retargetable by editing the
instrument reference.

## Idea

The Ichimoku cloud is a regime filter as much as a level: price above the
cloud is in an uptrend the market has already agreed on, price inside it is
noise. This strategy only buys the moment that agreement forms, and only
when momentum and trend strength agree with it:

- **Entry:** the close crosses above the cloud top on a bar close, the
  conversion line (9) is above the base line (26), and ADX(14) is at least
  20. All three must hold on the crossing bar.
- **Sizing:** risk 0.5% of the balance per trade against the stop distance,
  capped at 10% of the balance in notional.
- **Stop:** below the cloud bottom, offset by 0.5 ATR(14). If price falls
  back through the whole cloud, the breakout has failed.
- **Target:** 2R. The stop trails to breakeven after 1R.
- **Time stop:** 720 bars (12 hours on one-minute bars).
- One position at a time (`onlyWhenFlat`), repeat after each close.

Parameters (`conversion`, `base`, `spanB`, `adxMin`, `atrBuffer`, `riskPct`)
are document parameters, so a sweep can vary them without editing nodes.

## Reproduce the run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. The data is the
repository's own synthetic catalog: 20,000 one-minute bars of the seeded
random walk (seed 7, start price 50,000) that `write-sample-catalog`
generates, so no download or subscription is needed and anyone can rebuild
the exact input. This is synthetic data: the figures below prove the
document runs and reproduces, not that the strategy has an edge on a real
market.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zerardi-ichimoku-kumo-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zerardi-ichimoku-kumo-breakout/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account at 1,000,000 USDT and 10 BTC
with the engine's default simulated-venue fee and fill assumptions.
`result.json` is the engine's JSON result from that run; rerunning it
reproduces every figure below (only the run timestamps and elapsed time
differ).

## Reported figures (USDT)

| Figure | Value |
|---|---|
| Period | 2025-01-01T00:01Z to 2025-01-14T21:20Z (20,000 bars) |
| Orders | 128 |
| Positions | 40 closed, 0 open |
| Win rate | 62.5% (25 winners, 15 losers) |
| Ending balance | 1,003,538.35 |
| Realized PnL | +3,538.35 (+0.35%) |
| Fees | 8,025.01 |
| Max drawdown | 1,899.80 (0.19%) |
| Profit factor | 2.54 |
| Expectancy | +88.46 per position |

Fees are more than twice the net PnL even on this favourable synthetic
path, which is the honest headline: on one-minute bars the cloud crossing
fires often enough that costs, not direction, decide the result. A slower
candle series is the first thing to try before trusting this anywhere near
real data.
