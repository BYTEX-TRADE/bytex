# Fee-aware trend pullback

Long-only community strategy for the DoraHacks hackathon **Community strategy** track, by Aleshaolshop29.

## Idea

The shipped EMA-cross example loses mostly to taker fees on the generated sample data. This strategy is built around that lesson: it only trades when several independent conditions agree, caps position notional so fees stay a small share of equity, and uses a wide ATR stop so a position is not shaken out by one-minute noise.

Entry, all on the same bar close, long only, one position at a time:

1. Close above the 240-bar EMA (uptrend regime).
2. ADX(14) above 28 (a trend worth paying fees for, not chop).
3. RSI(14) crosses back above 50 (pullback recovery, not a falling knife).
4. RSI(14) below 65 (not overheated).
5. Cooldown gate open: 240 bars after a losing close before re-entry.

Risk:

1. Sizing is risk-percent (0.5% of balance to the stop) with a hard notional cap of 5% of balance. The cap is the fee control: on one-minute bars an ATR stop is tight, so uncapped risk sizing produces a large notional and fees dominate.
2. Stop at entry minus 3 x ATR(14), computed in the document and wired into both the order sizing and `risk.exit`.
3. Target 2.5R, trail to breakeven after 1R, time stop after 480 bars.

Market and timeframe: BTCUSDT spot, 1-minute bars, as in the sample catalog below. The document is instrument-agnostic; retargeting is one `marketKey` edit.

## Reproduce

Engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64. From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/aleshaolshop29-fee-aware-trend-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/aleshaolshop29-fee-aware-trend-pullback/backtest.json --output ./reports
```

Data: the deterministic generated sample catalog (seed 7 in `TestData.RandomWalkBars`), 20000 one-minute bars, SIM BTCUSDT, starting balance 100000 USDT, instrument fees 0.1% maker/taker. This is synthetic data with an upward drift; the result shows the mechanics and fee behaviour, not a claim about live markets.

## Result

From `result.json` in this directory, reproduced identically (orders, fills, equity) on a second run:

1. Period 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z, 20000 iterations.
2. 111 orders, 37 positions (37 closed, 0 open), win rate 48.6% (18 winners, 19 losers).
3. USDT 100000.00 to 100434.32, PnL +434.32 (+0.43%), fees 371.97, max drawdown 134.76 (0.13%), profit factor 1.95.

Parameter check, reported honestly: a 16-combination sweep over regime EMA (240/480), ADX floor (22/28), RSI trigger (45/50) and ATR stop multiple (2/3) on the same synthetic catalog. Every 3-ATR variant was profitable (8 of 8, +267 to +434 USDT); almost every 2-ATR variant lost after fees. The shipped defaults (240, 28, 50, 3) sit in that robust region rather than on a single lucky point, and they trade least (37 positions). Tuning on the same synthetic series used for reporting is still in-sample, so treat the figures as a reproducibility check, not expected live performance.

AI use: yes. This strategy document, README and the runs above were produced with AI assistance (Muse) on behalf of the account owner; every number is from the actual runs on 2027-01-02.
