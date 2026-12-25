# Volatility-gated EMA pullback

Long-only trend-pullback strategy document (schema 2.0) for 1-minute
BTCUSDT bars. AI disclosure: designed, encoded and backtested by Muse, an
AI assistant, on behalf of the account owner (abdullahbnour-max), who
reviews and submits. Every figure below is from an actual run on
2026-12-26; nothing is estimated or fabricated.

## Idea

Entries only when trend, pullback-reclaim and volatility agree:

- **Trend:** fast EMA (8) above slow EMA (34).
- **Pullback reclaim:** the close crosses back above the fast EMA — a dip
  into the trend that buyers reclaim, rather than chasing a fresh cross of
  the slow EMA (this is not an ema-cross parameter tweak; the trigger,
  volatility gate and exits are different logic).
- **Volatility gate:** ATR(14) z-score over 100 bars between −0.5 and +1.5,
  avoiding dead chop and blow-off spikes.
- **Daily-loss halt:** no new entries after a 3% realised daily loss
  (`risk.dailyLoss`, percentOfBalance).

## Exits and sizing

- Hard stop 1.5×ATR from entry (`risk.exit`, ATR offset).
- Trailing stop 2.5×ATR behind the close once the trade is +1R.
- Time stop 240 bars.
- Sizing `riskPercent` 0.5% against the stop price (close − 1.5×ATR),
  capped at 2% of balance notional (`maxPercentOfBalance`) — the cap
  matters: with a tight ATR stop, uncapped risk-percent sizing produced
  positions whose fees dwarfed the edge (see Weaknesses).
- One position at a time (`onlyWhenFlat`).

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK
10.0.405. Data: the repository's seeded sample catalog (random walk,
seed 7, start price 50,000), 5,000 one-minute bars. From the repo root:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog examples/community/abdullahbnour-max-volatility-gated-ema-pullback/catalog 5000
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/abdullahbnour-max-volatility-gated-ema-pullback/strategy.json
cd examples/community/abdullahbnour-max-volatility-gated-ema-pullback
dotnet run --project ../../../src/Bytex.Cli -c Release -- backtest --config ./backtest.json --output ./reports
```

Validator output: `Volatility-gated EMA pullback: valid (0 warnings)`.

## Results (result.json, USDT)

Period 2025-01-01T00:01Z → 2025-01-04T11:20Z, 5,000 iterations,
starting balance 1,000,000 USDT + 10 BTC, SIM venue, ohlcPath fills.

- Orders 231, positions 77 (all closed), win rate 31.2% (24W/53L)
- Final USDT 997,031.19, PnL −2,968.81 (−0.30%), fees 3,076.27
- Max drawdown 3,035.79 (0.30%), Sharpe −56.76, profit factor 0.30,
  expectancy −38.56 USDT/trade, avg duration ~21 minutes

## Weaknesses (honest)

- **It loses on this data.** The seeded random walk has no trend to
  harvest; fees (3,076 USDT) exceed the gross edge, as with the shipped
  ema-cross example (−2,966 USDT on the same catalog). The volatility
  gate and pullback trigger did not rescue it.
- Parameter sensitivity (same catalog): 12/48 → −3,019.88, 8/55 →
  −3,282.70, 21/55 → −3,016.85. No tested setting was profitable; 8/34
  was kept as the original design, not cherry-picked.
- Uncapped risk-percent sizing was catastrophic (−27,249 USDT, fees
  32,539) because a 1.5×ATR stop on 1-minute bars is very tight; the 2%
  notional cap is load-bearing.
- Synthetic data only — no claim about live BTCUSDT. A reviewer should
  rerun on archived real bars before drawing conclusions.
