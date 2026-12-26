# Plan fixed before any strategy backtest was run

Written 2026-12-26, before the price data was downloaded. Only the universe ranking (December 2020 quote volume) had been computed.

Idea: regress each coin's daily returns on BTC's. The part BTC does not explain is the coin's own drift. Trade its persistence, hedge the rest with BTC. The same regression supplies signal (t-statistic of alpha), hedge (beta), size (residual volatility) and regime (mean R squared).

Universe: BTC plus the 15 USDT perpetuals with the highest December 2020 quote volume that were already trading for all of October 2020. Coins that were delisted later stay in.

Data: Binance USD-M monthly 4h klines and funding rates, data.binance.vision, October 2020 to November 2026.

In-sample: 2021-01-01 to 2023-12-31. Holdout: 2024-01-01 to 2026-11-30. Warm-up bars before each start are read but not traded.

Costs in the base case: 0.05% taker fee plus 0.05% slippage on every fill, all historical funding. Signal at the 00:00 UTC close, fill at the open of the next 4h bar.

Grid (27 runs): lookback 30, 60, 90 days; entry |t| 1.0, 1.5, 2.0; max mean R squared 0.60, 0.75, 1.00 (1.00 switches the gate off).

Fixed, not tuned: exit when t crosses zero; 15% yearly residual volatility target; 10% cap per coin; 2x gross cap; stop at 4 daily residual sigmas; brake at 15% drawdown for 14 days; rebalance band 30% of target; hedge band 5% of equity.

Selection: for every grid point take the mean in-sample Sharpe ratio (daily, 365, funding included) over the point and its direct grid neighbours. Highest mean wins. A losing winner is still submitted.

The holdout is run once, with the winner. Controls (no BTC removal, gate off, buy and hold), cost and neighbour checks on the holdout come after that and change nothing.
Sat Dec 26 11:46:09 AM UTC 2026

# Selection, written before the holdout run
Sat Dec 26 12:00:08 PM UTC 2026
Rule result: lookback 90, entry 1.0, gate 0.60. Neighbourhood mean Sharpe 0.474, own Sharpe 0.751. It sits in a corner of the grid.
One extra in-sample run was made before the grid to test the tooling: 60 / 1.5 / 0.75, which is also a grid point.
Correction to the plan text: the Engine refuses AtTheOpen on plain market orders, so market-to-limit orders are used. Same fill time and price.
Grid file sha256: 338beea7174c0912b50d66386fe95d50f0a8e18be79c8a003550537431d40566
backtest.json sha256: dc339367b171e4e8a15e5a35c5efd566a3e8e14e35f022489b7c99217aed7cd6
