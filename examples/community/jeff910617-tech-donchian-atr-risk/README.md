# Donchian breakout with trend filter and ATR risk cap

> Status: engine-validated 2026-12-29 (commit 0cc833d, .NET SDK 10.0.405).
> `documents validate` (with and without `--catalog`): valid, 0 warnings.
> Engine backtest `result.json` is included beside this README; engine
> figures are reported in the engine section below and differ from the
> Python reference figures (fill timing and fee convention, disclosed).

## Idea
Long-only BTC trend following that only buys strength: a 20-day Donchian
breakout, confirmed by price above the 100-day SMA, gated by volatility
(ATR14 between 1% and 6% of price) so entries avoid both dead markets and
panic spikes. This differs from the EMA-cross example: entry is a range
breakout (not a moving-average cross), sizing is risk-based (not fixed),
and exits combine a resting ATR stop with a trend-break exit.

## Market / timeframe
BTC-USD spot, daily bars. Reference data: Coinbase Exchange public candles,
2021-01-01 to 2026-12-28, 2,188 bars, sha256
aaeb15f226605df5b907cf130a294d93fb1112d995251741a82c513adbaa0612
(`btc-usd-daily-coinbase.csv` in the submission workspace, fetched from the
public candles endpoint, no account needed). The engine document targets
`bx-market:v2/SIM/BTCUSDT` daily bars; prepare `./catalog` with BTCUSDT
daily bars for the same window before the engine run.

## Entry / exit
- Entry signal at daily close: close > prior 20-day high (Donchian upper,
  current bar excluded), close > SMA100, 1% <= ATR14/close <= 6%.
  Reference implementation fills at next day open (next-open convention;
  same-close fills would be an optimistic upper bound and are not used).
  Confirm the engine fill convention on the engine run and disclose any
  difference here.
- Stop: entry price - 2*ATR14, resting (`risk.exit`, anchor entry, ATR
  offset); gap-through fills at the open in the reference implementation.
  The order node also receives the computed stop price
  (close - 2*ATR14) because `riskPercent` sizing needs the stop input.
- Trend exit: close below SMA20 -> exit at next open (reference) /
  `act.close` on the cross bar (document).
- One position at a time (`onlyWhenFlat`), no leverage, no shorting.

## Position sizing / risk
Risk 1% of equity to the ATR stop, notional capped at 100% of balance
(`maxPercentOfBalance`). Worst planned loss per trade is therefore ~1%
before gap/slippage effects, which are charged explicitly (below).

## Costs and honest-test disclosure (reference implementation)
- Main run: 20 bps per side (fee + slippage). Final equity 118,237.47 USD
  from 100,000 (+18.24%), max drawdown 5.51%, 33 trades, win rate 45.5%,
  average hold 15.4 days, daily Sharpe (annualised) 0.656.
- Double-cost check (40 bps per side): +15.80%, max drawdown 5.98% -
  survives doubled costs.
- Buy-and-hold over the same tradable window: -18.37%. The strategy's low
  drawdown partly reflects low exposure (risk-capped sizing), not magic.
- Luck test: 200 random-entry runs (seed 42, same exit/risk rules),
  median +3.77%, 95th percentile +17.87%; strategy sits at the 95.5th
  percentile. Reported as-is; 33 trades is a small sample and this is a
  backtest, not evidence of future returns.

## Reproduce (reference implementation)
```sh
python3 backtest.py   # reads btc-usd-daily-coinbase.csv, writes result-python.json
```
Deterministic; luck test seed fixed at 42.

## Reproduce (Bytex engine)
Requires .NET SDK 10.0.100 (repo `global.json`) and a prepared `./catalog`
with SIM BTCUSDT daily bars.
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jeff910617-tech-donchian-atr-risk/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/jeff910617-tech-donchian-atr-risk/backtest.json --output ./reports
```
Record the engine commit, catalog source and checksum here after the run,
copy `reports/jeff910617-tech-donchian-atr-risk/result.json` beside this
README, and check fills / final account value / max drawdown against the
figures above.

## Engine run (2026-12-29, commit 0cc833dadc17d5e616a2109f1c7f184541184ab8)
Catalog prepared from the same Coinbase daily CSV above (sha256 as stated),
imported as SIM BTCUSDT daily bars:
```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider
```
(`btc.csv` = the Coinbase CSV with the first column renamed `date`->`timestamp`.)
Engine result (`result.json`): 100,000 -> 105,810.72 USDT (+5.81%),
max drawdown 6,294.71 USDT (6.27%), 34 closed positions (13 winners /
21 losers, win rate 38.2%), 68 fills, fees 990.63 USDT, profit factor 1.36,
Sharpe 0.23. Rerunning the backtest command reproduces these figures.

Difference vs the Python reference (+18.24%, DD 5.51%, 33 trades): the
engine fills entries/exits on the signal bar and triggers the resting stop
intrabar, while the reference fills at next open and checks the stop on
daily closes/opens; engine fees are the SIM instrument's 10 bps/side taker
(no added slippage) vs 20 bps/side charged in the reference. The engine
figures are the ones a reviewer reproduces; the reference section is kept
as the cost/luck sensitivity check. Both are backtests on one window with
a small trade count, not evidence of future returns.
