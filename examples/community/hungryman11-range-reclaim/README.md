# Range reclaim with hold confirmation

Community strategy track entry (DoraHacks Bytex hackathon). Prepared with AI assistance; figures below are from the actual Engine run recorded in `result.json`.

## Idea
Most midpoint crossings in a range are noise, and on 1-minute bars fees punish overtrading. This fee-aware revision waits for stronger evidence and trades smaller: the close must reclaim the midpoint of the prior **240-bar** range and **hold above it for 10 consecutive bars**, with RSI(14) below 65 so the reclaim is not already overbought. It buys the confirmed reclaim toward the range high, rather than catching the fall at the range low.

- **Market / timeframe:** SIM BTCUSDT, 1-minute bars (document retargets by editing the instrument ref).
- **Entry:** close > 240-bar range midpoint (current bar excluded from the range) for 10 bars, and RSI(14) < 65. Long only, one position at a time (`onlyWhenFlat`).
- **Exit:** stop at range low minus 0.5×ATR(14); target at range high; trail to breakeven after 1R; 240-bar time stop.
- **Sizing / risk:** riskPercent 0.25% of balance per trade, capped at 10% of balance notional — the cap is deliberate fee control, since commissions were the dominant cost in the first version.

## Files
- `strategy.json` — Engine v2 strategy document.
- `backtest.json` — runnable backtest config (SIM, 100,000 USDT start, catalog at `./catalog`).
- `result.json` — Engine result from the run below.

## Recorded run
- **Engine commit:** `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- **Dataset:** generated sample catalog, 5,000 synthetic SIM BTCUSDT 1-minute bars, seed 7, start price 50,000, period 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z.
- **Validation:** `valid (0 warnings)`, including with `--catalog ./catalog`.
- **Orders / positions:** 120 orders, 40 closed positions (16 winners, 24 losers, 40.0% win rate).
- **Final account value:** 99,861.13069705 USDT from 100,000 USDT (−138.86930295 USDT, −0.13886930295%).
- **Maximum drawdown:** 192.50982579 USDT (0.19250982579%).
- **Fees / commissions:** 798.28365291 USDT. Still negative after fees; no profitability is claimed.

## Iteration disclosure (no undisclosed cherry-picking)
The first version (60-bar lookback, 2-bar hold, RSI<65, 0.5% risk, 25% cap) lost −2.50% with 191 orders / 64 positions and 3,149.76 USDT fees on this same catalog — fees dominated. We then ran a disclosed grid on the **same seed/catalog**: lookback {60,120,240}, hold {2,5,10}, RSI cap {55,65}, buffer {0.5,1.0} ATR at 0.25% risk (36 runs, all negative, −3.10% to −0.15%), plus follow-ups on lookback {180,240,360}, hold {7,10,15}, risk {0.1,0.25}, notional cap {5,10,25}%, time stop and trail variants. The single best grid cell (−0.15%, 240/5) had only 3 positions and was rejected as too thin. The submitted parameters (240/10, RSI<65, 0.25% risk, 10% cap) were chosen for a balanced 40 positions with fees cut ~75% versus v1, not as the maximum-return cell. All selection was in-sample on synthetic data, so this is parameter fitting to a random walk — it demonstrates fee-aware design and reproducibility, not edge.

## Reproduce
From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hungryman11-range-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/hungryman11-range-reclaim/backtest.json --output ./reports
```

The sample generator uses seed 7 by default (`TestData.RandomWalkBars`). Compare `reports/hungryman11-range-reclaim/result.json` with the submitted `result.json`; run timestamps/elapsed time may differ.

## Honesty notes
Generated/sample data proves reproducibility, not profitability. The strategy remains net-negative after fees on this dataset. No engine code is changed by this entry.
