# Profit Reserve | test plan

Freeze the plugin, configuration and these tests of the hypothesis on the fork before retrieving the monthly archives for this study. Prior BTC history, including other Binance backtests on portions of the period, and the public comparison numbers are known. This is a historical replication exercise with fixed choices, not an unseen market.

## Primary comparison

Use Binance spot BTCUSDT one-hour archived bars from January 2018 through November 2026 inclusive. Stamp bars at the end of the hour, keep gaps, start flat with 100,000 USDT, charge 10 bp each way and close at the end. Tick 0.01, lot 0.00001, minimum buy 5 USDT. Use engine market fills, a 10% bar participation cap, no additional random slip. Dedicated cash account, no leverage. The checked-in small run starts fresh in January 2020 and covers the year of the March crash. The full period decides the claims.

On each available UTC midnight close, switch on each of three channels at 80% of the prior 28, 63 or 112 observations' range, switch off at or below 35%, and retain state in between. A flat range needs a strict rise to switch on. Earmark 40% of the highest positive gain seen at those closes, with no expiration. Each active channel targets 30% of the remaining equity. Skip small changes below 5% of equity unless exiting or short of the cash target. Freeze the target in USDT for execution one hour later. Size at that bar's close and discard missed orders. The reserve is a target, never a guarantee.

1. Does the reserve reduce full-period maximum hourly drawdown relative to exactly the same channels with the reserve set to zero?
2. Does it beat the reported +195.4% return AND stay below the 29.78% maximum drawdown in the published comparison? Test both strictly. The reference uses different orders and has its own 30-day objective. This is a comparison to published numbers, not a head-to-head rerun.
3. Is its drawdown smaller than the zero-reserve counterpart in a majority of rolling two-year BTC windows? Use monthly starts, January 2018 to December 2024, with a fresh account each time. Use the fully filled reference model with hourly closing marks. Treat ties as failures and overlapping windows as descriptive only.

## Controls

Run BTC with constant 40% rebalancing using the same 5-point band and with initial buy-and-hold allocations of 40% and 95%. Stress the main rule separately at 30 bp and at six hours' delay. Transfer the frozen parameters to ETHUSDT over the same period, both with and without reserve, tick 0.01 and lot 0.0001. Check the annual BTC resets for all nine calendar years, ending November for 2026. Compare a grid of reserve fractions 0, 20, 40, 60 and 80 percent at delays 1, 6 and 12 hours across the rolling windows. Keep the original rule even if a variant does better.

Compare the submitted run twice and independently check cash, holdings, fees and equity from fills. Flag unavailable data, partial trades and unexplained differences. The number of scenarios is not evidence of independent trials.
