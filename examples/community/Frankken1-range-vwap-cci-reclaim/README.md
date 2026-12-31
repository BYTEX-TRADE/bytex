# Range VWAP CCI reclaim

A long-only mean-reversion strategy document (JSON v2) for **BTCUSDT spot, 1-hour bars**.
It only trades when the market is measurably *not* trending, which is the part most
mean-reversion examples skip: fading a stretch inside a strong trend is how these
strategies bleed.

## Idea

Four conditions must all hold on the same closed 1h bar:

1. **Range regime** — the 48-bar linear regression R-squared is below 0.25, so a
   straight line explains little of the last two days. In a trend this gate stays shut.
2. **Stretch** — close is below the daily VWAP lower band (k = 1.5, 48-bar deviation window).
3. **Washout** — CCI(20) is below −150.
4. **Rejection** — the bar is a bullish pin bar (lower wick at least half the range,
   body at most 40% of the range): sellers pushed down and were bought back.

## Risk rules

- Fixed notional sizing: 5,000 USDT per entry on a 100,000 USDT account, only when flat.
- Stop 1.5% below the fill, target 2R, stop trails to breakeven (+0.05% lock-in) after 1R.
- Time stop after 24 bars (24 hours): a reclaim that has not worked in a day is closed.
- Cooldown of 16 bars after a losing close before the next entry.

## Backtest

Real Binance spot BTCUSDT bars, 2025-01-01 to 2025-06-30, 4,344 one-hour bars
(aggregated from the official 15m monthly archives at data.binance.vision;
`prepare-data.sh` reproduces the catalog). Fees are the instrument's 0.1% taker tier.
Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

| Figure | Value |
|---|---|
| Positions (closed) | 13 |
| Win rate | 38.5% (5W / 8L) |
| Ending balance | 100,060.43 USDT (+60.43, +0.06%) |
| Fees paid | 130.31 USDT |
| Max drawdown | 163.73 USDT (0.16%) |
| Profit factor | 1.18 |
| Expectancy | +4.65 USDT per position |

Honest caveats: 13 trades is a small sample and the gross edge before fees
(+190.74 USDT) is mostly eaten by the 0.1% fee tier. The same idea on 15-minute
bars lost −1.21% over the same period (81 positions, 809.96 USDT of fees) —
the timeframe, not the signal, is what makes it viable. Sensitivity on 1h:
loosening CCI to −100 and R-squared to 0.35 gave −19.34 USDT (18 positions);
the submitted strict gates with a 0.8% stop gave −8.68 USDT (13 positions).
This is a risk-controlled example, not a claim of a durable edge.

## Reproduce

From the repository root:

```sh
cd examples/community/Frankken1-range-vwap-cci-reclaim
./prepare-data.sh
dotnet run --project ../../src/Bytex.Cli -- documents validate --document strategy.json --catalog ./catalog
dotnet run --project ../../src/Bytex.Cli -- backtest --config backtest.json --output ./reports
```

`documents validate` prints `Range VWAP CCI reclaim: valid (0 warnings)`.
The backtest writes `reports/frankken1-range-vwap-cci-reclaim/result.json`,
matching the submitted `result.json` (13 positions, ending balance
100060.43124095 USDT). Note `prepare-data.sh` adds the BTCUSDT instrument
definition manually because `catalog fetch-instruments --venue BINANCE`
returns HTTP 451 from restricted locations.
