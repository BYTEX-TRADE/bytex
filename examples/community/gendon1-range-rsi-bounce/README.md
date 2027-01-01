# Range RSI bounce (ADX-filtered mean reversion)

A long-only mean-reversion strategy document (Engine strategy document format
v2, no C#). It buys an RSI oversold bounce **only while ADX says the market is
ranging**, because the same bounce signal in a strong downtrend is usually just
a pause before the next leg down.

## Idea

- **Market / input:** BTC/USDT spot, 1-minute bars (`bx-market:v2/SIM/BTCUSDT`
  in the submitted backtest; retarget the instrument ref to run it elsewhere).
- **Entry:** RSI(14) crosses back **up** through the oversold line (30) while
  ADX(14) is below 25 (range regime) and the post-close cooldown has expired.
  Market buy, fixed 0.05 BTC, only when flat.
- **Exit:** `risk.exit` places a 0.8% stop and a 1.2% target from the fill,
  plus a 240-bar (4h) time stop so a dead bounce does not sit open.
- **Risk rules:** one position at a time (`onlyWhenFlat`), 30-bar cooldown
  after any close, fixed size — no martingale, no averaging down.

All thresholds are document parameters (`rsiPeriod`, `oversold`, `adxPeriod`,
`adxMax`, `size`, `stopPercent`, `targetPercent`), so a sweep can vary them
without editing the graph.

## Reproduce the reported figures

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405,
Ubuntu 24.04 x86_64.

The submitted run uses the Engine's own deterministic synthetic catalog
(random-walk minute bars, seed 7 in `examples/Bytex.Examples/TestData.cs`), so
anyone can regenerate the exact input — no subscription data:

```sh
# from the repository root
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/gendon1-range-rsi-bounce/catalog 50000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gendon1-range-rsi-bounce/strategy.json
cd examples/community/gendon1-range-rsi-bounce
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account at 1,000,000 USDT + 10 BTC, taker
fee 0.1% (the SIM instrument's fee), no parameter overrides, no extra seed.

## Results (result.json, this configuration)

Period 2025-01-01T00:01Z → 2025-02-04T17:20Z, 50,000 one-minute bars.
Figures a reviewer can check in `result.json`:

| Figure | Value |
| --- | --- |
| Positions (closed / open) | 61 / 0 |
| Win rate | 67.2% (41 winners, 20 losers) |
| Final USDT balance | 1,001,494.52 (start 1,000,000) |
| Realized PnL | +1,494.52 USDT (+0.15%) |
| Fees paid | 822.02 USDT |
| Max drawdown | 393.20 USDT (0.04%) |
| Profit factor | 2.47 |
| Expectancy | +24.50 USDT per position |
| Avg position duration | 2h 36m |

Rerunning the configuration reproduces these figures exactly (verified twice).

**Honest caveat:** the input is a synthetic random walk with a slight upward
drift, which flatters mean reversion. These numbers prove the document runs,
trades, respects its risk rules and is reproducible — they are not evidence of
an edge on real BTC/USDT data. The next step before trusting it would be the
same document over an archived real catalog.
