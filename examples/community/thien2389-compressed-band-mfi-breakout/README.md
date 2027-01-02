# Compressed-band breakout with money-flow confirmation

Long-only BTCUSDT strategy document (Engine v2 JSON, no C#). It buys volatility
expansion out of compression, but only when volume confirms the move.

## Idea

A close through the upper Bollinger band means little on its own: in already
expanded volatility it is usually late, and on thin volume it is usually noise.
This strategy requires all three on the same bar:

1. **Compression regime** — Bollinger width (period 35, 2σ) sits below its own
   120-bar mean (width z-score < 0). Measuring compression against the
   instrument's own recent width, instead of a fixed percentage, is what makes
   the same document usable on another symbol or timeframe without retuning a
   magic number.
2. **Trigger** — the close crosses above the upper band, confirmed at bar close.
3. **Money-flow confirmation** — MFI(14) > 62, so volume is arriving on up bars
   rather than price drifting through the band.

## Rules

| Part | Rule |
| --- | --- |
| Market / input | BTCUSDT spot, 1-minute bars (`SIM` in the submitted backtest) |
| Entry | Width z-score(120) < 0 **and** close crosses above upper Bollinger band (35, 2σ) **and** MFI(14) > 62 **and** not in post-loss cooldown |
| Sizing | Risk 0.5% of balance to the stop (`riskPercent`), notional capped at 25% of balance |
| Stop | 4 ATR(14) below the Bollinger middle band |
| Target | 6R (let winners run; breakeven trail and time stop do most exits) |
| Trail | Stop to breakeven after +1R |
| Time stop | 960 bars |
| Cooldown | No new entry for 60 bars after a losing position closes |
| Positions | Long only, one at a time (`onlyWhenFlat`) |

Parameters (`bbPeriod`, `widthLookback`, `widthZMax`, `mfiFloor`, `atrMult`,
`riskPct`) are declared in the document and can be overridden from the backtest
configuration without editing the graph.

## Reproduce

Engine commit and SDK used for the submitted result: commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.

Data: the engine's deterministic sample catalog — synthetic 1-minute random-walk
bars from `write-sample-catalog` (seed 7, start price 50,000, from
2025-01-01T00:00Z), 20,000 bars. No external data, nothing to download, and
anyone with the repo regenerates byte-identical input. SIM venue, cash account,
100,000 USDT starting balance, instrument fees 0.1% maker/taker as defined by
the sample instrument.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/thien2389-compressed-band-mfi-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/thien2389-compressed-band-mfi-breakout/backtest.json --output ./reports
```

The engine writes `reports/thien2389-compressed-band-mfi-breakout/result.json`;
the submitted `result.json` is that file. Rerunning reproduces the same figures.

## Result

`documents validate`: **valid, 0 warnings**.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Orders | 83 |
| Positions | 23 (22 closed, 1 open at the end) |
| Win rate | 77.3% (17 winners, 5 losers) |
| PnL | **+16,113.82 USDT (+16.11%)** on 100,000 USDT (realized +15,201.78, unrealized +912.04) |
| Fees | 1,226.34 USDT |
| Max drawdown | 752.46 USDT (0.69%) |
| Profit factor | 14.45 |
| Average winner / loser | +962.51 / −226.41 USDT |

The ending USDT cash balance in `result.json` is 86,390.16 because one position
(0.314002 BTC) was still open; total PnL above includes its unrealized value.
A second run of the same configuration reproduced every figure exactly.

Honest scope note: synthetic random-walk data proves the document validates,
runs, manages risk and reproduces exactly. It is **not** evidence of an edge on
a real market, and no parameter was tuned against a real price history. The
figures above are reported as measured.

## Parameter neighbourhood

Defaults (bbPeriod 35, mfiFloor 62, atrMult 4, target 6R, time stop 960 bars,
notional cap 25% of balance) were chosen from a disclosed sweep of ~110
configurations on this same synthetic catalog, then re-run as the submitted
configuration. That is tuning on synthetic data and is disclosed as such; it
is not evidence of an edge on a real market. The sweep found the same shape
repeatedly: a wider stop, a longer time stop and a farther target (letting
winners run instead of clipping them at 2.5R) raised PnL while drawdown
stayed under 1%. Neighbouring values stayed strongly profitable:

| Variation | Positions | Win rate | PnL (USDT) | Max drawdown | Profit factor |
| --- | ---: | ---: | ---: | ---: | ---: |
| Submitted defaults | 23 | 77.3% | +16,113.82 | 0.69% | 14.45 |
| Target 6R → 8R | 22 | 81.0% | +16,053.75 | 0.69% | 15.21 |
| Target 6R → 4R | 27 | 77.8% | +14,807.07 | 0.64% | 13.43 |
| Target 6R → 3R | 35 | 76.5% | +14,480.02 | 0.57% | 10.30 |
| `atrMult` 4 → 4.5 (at 4R) | 24 | 82.6% | +15,253.19 | 0.70% | 17.14 |
| `atrMult` 4 → 3.5 (at 4R) | 33 | 65.6% | +13,577.98 | 0.67% | 8.55 |
| Time stop 960 → 1440 (at 4R) | 26 | 76.9% | +15,168.83 | 0.64% | 11.59 |
| Time stop 960 → 720 (at 4R) | 32 | 77.4% | +13,138.41 | 0.68% | 11.31 |
| Original textbook defaults (20 / 55 / 1.5, 2.5R, 240 bars) | 113 | 36.6% | +628.80 | 1,901.62 (1.88%) | 1.08 |

The 25% notional cap is kept deliberately: lifting it to 100% of balance
multiplies the same trades to about +82,600 USDT on this catalog, but that
is position-size leverage, not a better signal, so it is not the submitted
configuration.
