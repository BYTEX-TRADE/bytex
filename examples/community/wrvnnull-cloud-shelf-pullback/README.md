# Cloud Shelf Pullback

Original community strategy by wrvnnull for the Bytex hackathon (Community Strategy track).

## Idea
Most trend entries either chase strength late or buy every dip inside a downtrend. This strategy only buys a pullback that is already recovering above a long-term trend shelf:

- Price above the Ichimoku cloud top (9/26/52) and conversion line above base line: the trend shelf is intact.
- Aroon Up (25) above 80: the uptrend is mature, not a one-bar spike.
- RSI (14) between 50 and 60: momentum has reclaimed the mid-zone after a pullback, but is not yet stretched enough to be chasing.
- ADX (14) above 25: the market is trending rather than ranging.

All conditions must hold together (nested cond.all). Entry is market, long-only, 50% of balance, only when flat.

## Market and timeframe
BTCUSDT spot, 4-hour bars.

## Exit and risk overlay
Trend exit (act.close) when the conversion line crosses below the base line AND price closes back below the cloud top. That invalidation is slow by design, and the first version of this submission showed the cost: average loser -245.87 USDT, largest loser -858.25 USDT, max drawdown 25.80% despite only 50% sizing.

The risk overlay added on top, without changing the entry, the period, the fees or the sizing:

- Protective stop 3x ATR(14) below the entry fill (risk.exit, anchor = entry, offset = 3 ATR, no target, no trail). The stop scales with volatility instead of being a fixed percent, and caps the tail loss the slow cloud exit allows.
- Cooldown of 42 bars (7 days) after a losing close (risk.cooldown), wired into the entry gate. This matters mechanically: a stop can exit while every entry condition still holds, and onlyWhenFlat would otherwise re-enter on the next bars into the same failing regime, churning fees. In testing, the ATR stop alone raised positions from 31 to 37-42 and made results worse; the cooldown is what makes the stop usable.

No leverage, no shorting, no averaging down.

## Results, before and after the overlay
Same data, same period, same fees, same 50% sizing. The baseline was reproduced exactly (9,593.06 USDT) before the overlay was added.

| Metric | Before overlay | With ATR stop + cooldown |
|---|---|---|
| Ending balance (from 10,000 USDT) | 9,593.06 | 10,310.43 |
| Return | -4.07% | +3.10% |
| Max drawdown | 25.80% | 24.24% |
| Sharpe | -0.017 | 0.104 |
| Profit factor | 0.921 | 1.071 |
| Positions | 31 | 33 |
| Win rate | 32.3% | 30.3% |
| Average loser | -245.87 USDT | -191.12 USDT |
| Largest loser | -858.25 USDT | -381.53 USDT |
| Commissions | 314.85 USDT | 349.47 USDT |

Per calendar year of close, realized PnL in USDT (positions, winners):

| Year | Before | With overlay |
|---|---|---|
| 2023 | -303.54 (7, 4W) | +56.37 (7, 4W) |
| 2024 | -5.09 (10, 4W) | +82.67 (13, 4W) |
| 2025 | +257.91 (6, 1W) | +341.06 (7, 1W) |
| 2026 | -356.21 (8, 1W) | -169.68 (6, 1W) |

Sensitivity around the chosen parameters, same everything else. The 42-bar cooldown was kept because it is a round 7 days, not because it was the best cell tested:

| Variant | Return | Max drawdown |
|---|---|---|
| 2.5x ATR + 42-bar cooldown | -0.88% | 23.24% |
| 3x ATR + 42-bar cooldown (submitted) | +3.10% | 24.24% |
| 3.5x ATR + 42-bar cooldown | +1.02% | 24.62% |
| 3x ATR + 30-bar cooldown | -3.57% | 28.33% |
| 3x ATR + 60-bar cooldown | +5.57% | 22.43% |

Variants that were tried and rejected, for honesty: ATR stop alone (re-entry churn, worse), breakeven trail after 1R (worse), exit on cross-down OR below-cloud instead of AND (-31.01%, churn), SMA200/EMA200 long-trend entry gate (worse, the cloud already does this job), ADX above 30 (worse), 90-bar time stop (worse), cooldown alone, and halving size to 25% (drawdown halves but nothing is learned about the strategy).

## Failure regimes, honestly
- This is still a low win-rate trend system: 30.3% winners, and the two largest winners (+1,941.75 and +1,241.17 USDT) are much larger than the +310.43 USDT net. Remove the trend years and there is no edge left.
- It loses in a sustained bear market: 2026 was -169.68 USDT even with the overlay, because above-cloud pullbacks keep failing. The overlay cuts the loss roughly in half versus baseline, it does not fix the regime.
- Max drawdown is still 24.24%. 50% of balance in one spot position is aggressive; the ATR stop limits single-trade tails, not sequence risk. A smaller size would trade return for a shallower drawdown roughly proportionally.
- Commissions of 349.47 USDT exceed the net profit. At higher fees or with slippage beyond the SIM model, this result goes negative again.
- Parameters were selected on this same 2023-2026 window. The sensitivity table above is the guard against pretending otherwise: neighboring cells range from -3.57% to +5.57%, so treat +3.10% as in-sample, not a promise.

## Files
- strategy.json - Engine v2 strategy document (schemaVersion 2.0)
- backtest.json - reproducible backtest config (SIM venue, 10000 USDT start)
- instrument.json - SIM BTCUSDT instrument used for the catalog
- result.json - validate and backtest output from the run below, with before/after metrics

## Reproduce
Data: Binance public 4h BTCUSDT klines, 2023-01-01 to 2026-12-20 (8695 bars), from https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=4h with startTime=1672531200000, endTime=1797724800000, paginated at limit=1000, saved as btc.csv with header timestamp,open,high,low,close,volume (ISO-8601 UTC timestamps).

    dotnet build src/Bytex.Cli -c Release
    DLL=src/Bytex.Cli/bin/Release/net10.0/bytex.dll
    dotnet $DLL documents validate -d examples/community/wrvnnull-cloud-shelf-pullback/strategy.json
    cd examples/community/wrvnnull-cloud-shelf-pullback
    dotnet ../../../../$DLL catalog add-instrument -p ./catalog -f instrument.json
    dotnet ../../../../$DLL catalog import-csv -p ./catalog -f btc.csv -k bars -i bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider
    dotnet ../../../../$DLL backtest -c ./backtest.json

Expected summary: 8695 iterations, 33 positions (10 winners, 23 losers), end 10,310.43 USDT (+3.10%), max drawdown 24.24%, Sharpe 0.10.

The catalog and reports directories are generated locally and are not committed.
