# Session repair

Can a recovery above the UTC open pay for a round trip? [Run the default JSON](#reproduce) with the stock engine. The [optional C# node](#closed-equity-brake) reduces the actual order quantity or blocks an order after losses.

**Why did the no-target alignment trade flip sign?** [Daily market states and reproduction](REGIME.md) · [Exit attribution](regime-exits.svg) · [144 runs](regime-runs.csv). The 2023 gain came from trades held to the time exit. The optional [daily filter](Brake/RegimeNode.cs) earned 2,637.90 USDT over 290 held-out trades after modeled costs. Only four of twelve blocks were profitable. Doubling proportional costs turned the gain into a 508.05 USDT loss. The rule failed its [fixed criteria](regime-plan.md) and the default stays unchanged.

**Can a slower signal pay for execution?** [Three hourly setups](TREND.md) · [Net per trade](trend.svg) · [210 engine runs](trend-runs.csv) · [Fixed protocol](trend-plan.md). An optional [15m node](Brake/TrendNode.cs) tests compression breakouts, trend pullbacks and multi-timeframe alignment. All three lost money after fees and modeled slippage on four previously unused assets. Removing the target on alignment gained 3,777.87 USDT in development but lost 5,130.55 USDT on the holdout. The default remains unchanged.

**What happens when the recovery fails?** [New study and reproduction](STRUCTURE.md) · [70 engine runs](structure-runs.csv) · [Continuation by prior structure](structure.svg). In eight held-out asset-years the price rebounded by 8.55 bp on average over six hours after failure. The interval includes zero. Waiting for a second recovery with higher lows reduced total loss but worsened net per trade from −3.27 to −4.11 USDT against first recovery with the same brake. The new node is experimental. The original JSON remains the default.

**Does a slower clock help?** [First-recovery study and reproduction](CYCLE.md) · [54 runs](cycle-runs.csv) · [Event intervals](cycle.svg). In 2018–19, 1,579 unfiltered 1m signals averaged −23.08 bp after fees at six hours. With both confirmations and the account brake, 15m doubled the number of trades and increased fees from 55.05 to 145.70 USDT. All six asset-year runs started separately. The slower candidate failed the [decision rule](cycle-plan.md) and remains an experiment.

**Earlier confirmation test.** Does the first recovery work better with a rising trend and above-average volume? The [standalone variant](confirmed.json) compares the 60-minute and one-day averages and checks the confirming minute's volume against its hourly mean. On six previously unused 2020–21 blocks, it lost 210.39 USDT over 88 trades versus 1,017.70 over 267 for the default. Only three blocks were positive. Average loss per trade improved there but worsened on 2022–26 data. The variant missed the [predefined threshold](signal-plan.md), so the default stays unchanged. [Results and commands](CONFIRMATION.md) · [105 engine runs](confirmation.csv)

**The default filters reduce exposure. Average net loss per trade still rises from 5.03 to 5.14 USDT.** With independent 100,000 USDT starts in each of 15 market-year blocks, the default cut fees by 75.1% and reduced both loss and maximum drawdown in every block. Only SOL in 2023 finished positive (+2.06 USDT). These blocks reuse previously examined data.

| 2022 through Nov 2026 | Trades | Fees, USDT | Gross, USDT | Net, USDT |
|---|---:|---:|---:|---:|
| Original | 3,960 | 19,285.27 | −614.56 | −19,899.83 |
| ATR and cooldown, no fee filter | 2,205 | 11,374.67 | +531.04 | −10,843.63 |
| ATR and fee filter, no cooldown | 1,031 | 5,201.54 | −184.07 | −5,385.61 |
| **Default JSON** | **957** | **4,811.38** | **−106.72** | **−4,918.10** |
| Default plus closed-equity brake | 926 | 4,598.98 | +1.89 | −4,597.10 |
| Default at double fees | 954 | 9,592.95 | −143.53 | −9,736.47 |

Sums across BTC, ETH and SOL are for cost attribution. Each market and year starts flat. There is no compounding or shared portfolio. [All 75 runs](controls.csv) · [Market and limit orders](execution.csv) · [Method, exclusions and original study](EXPERIMENTS.md)

![Commission totals by asset](costs.svg)

**Would a cheaper entry help?** A separate limit-order test submitted 1,031 bids on the same signals as the market version without cooldown. Just 488 filled. The other 543 expired after 30 bars. The bids improved aggregate net results on filled dates by 2,534.27 USDT, but still lost 2,722.97 USDT overall. [Order comparison and limitations](EXPERIMENTS.md#market-versus-limit-orders)

## Default rules

- Use completed one-minute bars. A candle closing exactly at midnight finishes the prior UTC session.
- Track the open and lowest price so far. Once the low is at least 0.30% below the open, require three consecutive closes strictly above the open. Equality breaks the streak. Require at least three bars today and accept bar 960 at the latest.
- Consume the first recovery **before** the filters. Never retry later that day. Require a warmed-up, positive Wilder ATR(14) at most 0.15% of the close. The ATR continues across session boundaries.
- Require `100 × (session high so far / close − 1) ≥ roomPct`. The 0.25% hurdle allows 10 bp per side plus a 5 bp buffer. This is a price distance to a known high. It cannot predict a retest or guarantee that the move will cover costs. The order still targets 1.2%. The hurdle is explicit and does not read venue fees. The double-fee test keeps it fixed.
- Block signals for 1,440 evaluated minute bars after a realized loss, including fees. A resting stop may fill before the bar evaluation. A time exit fills after evaluation, so the next bar starts the countdown. Missing days contribute no bars.
- Buy at market only while flat. At signal close P with free USDT B, round down `min(0.05 BTC, 0.05 × B / P, 5000 / P)` to 0.000001 BTC. Cash only, no shorts or leverage. A 0.6% stop implies up to 30 USDT of planned price risk at the sizing reference. Fees, fill prices, gaps and partial execution can raise losses above that figure.
- Stop 0.6% below entry, target 1.2% above. Submit a time exit after 360 bars if still open. The 10% bar volume participation limit can delay completion.

## Closed-equity brake

The optional [plugin](Brake/SessionBrake.cs) inserts a node between the engine's capped sizing and the order. It takes the starting free quote balance from a dedicated, initially flat spot account and tracks this strategy's realized position results. There is no external cash flow. It reads only completed position events from the same market and strategy.

- At 0.5% drawdown from the closed-equity peak, halve the capped quantity and round down to the lot step. Restore full size below 0.5%. Reject sub-minimum sizes.
- At 1% stop opening positions for the rest of that independent run. A loss can overshoot this threshold. Open-position losses are outside this measure.
- After three consecutive losses, skip the next two UTC dates and reset the streak. Keep the default cooldown as well. Both checks run before order submission.

The engine reduced 19 orders and skipped 33 otherwise eligible signals after loss streaks. No historical block hit the halt. In a separate 110-day sequence of repeated stops, 38 positions opened, 25 at half size. The pause blocked 12 signals and the halt blocked 22 after the ordinary cooldown. [Executable stress test](test_brake.py)

## Original signal study

The following tables and figures use [baseline.json](baseline.json), preserved from the previous submission. The current [strategy.json](strategy.json) adds the filters above.

Does waiting for three closes above the UTC open improve the first recovery after a sell-off? On BTCUSDT, waiting skipped 41 losing trades. It saved 822.08 USDT on those dates but cost 974.88 USDT across the 1,185 dates when both rules traded. **Waiting lost an additional 152.80 USDT overall.** These are sums of net differences across independent calendar blocks, without compounding.

[Attribution and skipped dates](EXPERIMENTS.md) · [Annual results](folds.csv) · [BTC, ETH and SOL](markets.csv)

![Three closes vs one by year](attribution.svg)

## What held up?

| BTC block | One close, net USDT | Three closes, net USDT | Rolling choice, net USDT |
|---|---:|---:|---:|
| 2022 | −966.48 | −1,073.82 | — |
| 2023 | −526.58 | −609.51 | — |
| 2024 | −1,227.56 | −1,017.06 | −971.88 |
| 2025 | −1,273.48 | −1,328.06 | −1,059.30 |
| 2026 Jan–Nov | −1,794.55 | −1,913.01 | −1,733.88 |

All 60 combinations lost money after fees in each of 2022–25. Selecting by net P&L over the previous two years reduced losses versus the fixed three-close rule in each subsequent block. None of those selections earned a positive net return. Only the last block was kept outside the grid.

![Monthly net and drawdown](history.svg)

**Optional risk controls.** Refusing the first recovery when ATR(14) exceeded 0.15% of price reduced both loss and drawdown in 14 of 15 market-year comparisons. It also traded less. Against the expected result from keeping an equal number of original trades, it improved 10 of 15. Changing the stop to four ATR helped in only five comparisons versus the veto alone. BTC 2025 got worse with either change. The original remains the reference for these experiments. [Experiments, risks, heatmap and full reproduction](EXPERIMENTS.md)

## Original two-year controls

![Gross and net P&L over the two original BTC blocks](monthly.svg)

The original rules and size limits were set before these two historical runs. Use 2024 as the reference and 2025 as a chronological holdout. Each starts flat with 100,000 USDT. No fitting or parameter changes between years. This is a retrospective check. Both periods were also replayed on the previous engine during development.

| Year | Round trips | Fills | Gross USDT | Fees USDT | Net USDT | Max drawdown USDT |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2024 | 259 | 518 | 681.17 | 1,698.22 | −1,017.06 | 1,181.46 |
| 2025 | 241 | 485 | 966.05 | 2,294.11 | −1,328.06 | 1,487.80 |

Three orders in the 2025 base run filled over two minutes each. At unchanged fills, gross P&L divided by total traded notional covers only 4.01 and 4.21 basis points per side respectively. The model charges 10 bp per fill.

| One change from base | 2024 net USDT | 2025 net USDT |
| --- | ---: | ---: |
| Confirm on the first close | −1,227.56 | −1,273.48 |
| Original fixed 0.05 BTC, no caps | −1,017.67 | −1,421.65 |
| Double fees to 20 bp per fill | −2,712.78 | −3,597.49 |
| Additional 5 bp cost on each fill, fixed trades | −1,866.17 | −2,475.12 |

The limits reduced 142 of the 241 holdout orders to buy. Peak entry notional at the signal fell from 6,242.34 to 4,993.28 USDT. Maximum drawdown fell from 1,605.37 to 1,487.80 USDT and the worst closed trade improved from −49.91 to −39.92 USDT. The difference was small in 2024, when only nine entries hit a cap.

The [full comparison](results.csv) includes a separate one-tick execution run. In [Bytex 1.0.1](https://github.com/BYTEX-TRADE/bytex/blob/0cc833dadc17d5e616a2109f1c7f184541184ab8/docs/concepts/backtesting.md), default close-based market fills move halfway toward the adverse extreme of the candle. The one-tick rule can replace that estimate and improve fills. The extra 5 bp row instead subtracts a fixed cost from recorded turnover, without resizing or rematching. Candles cannot reconstruct the actual order book or latency.

## Reproduce

Use .NET 10 (tested with SDK 10.0.405 on macOS arm64) and Python 3.10+ with the standard library. Copy this directory into the same location in a clean checkout of [engine 0cc833d](https://github.com/BYTEX-TRADE/bytex/tree/0cc833dadc17d5e616a2109f1c7f184541184ab8). Run from the repository root with fresh output paths. The earlier engine at a0e400c used different midnight and execution conventions.

```sh
entry=examples/community/gaoxiaolei-s59-session-repair
dotnet build -c Release -m:1
dotnet run -c Release --no-build --project examples/Bytex.Examples -- write-sample-catalog ./session-catalog 43200
dotnet run -c Release --no-build --project src/Bytex.Cli -- documents validate --document "$entry/strategy.json" --catalog ./session-catalog
dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$entry/backtest.json" --output ./sample
# Optional trend + volume, same catalog and risk controls
dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$entry/backtest-confirmed.json" --output ./confirmed
python3 -B "$entry/test_confirmation.py"
python3 "$entry/study.py" --boundary --out ./edge-check
python3 -B "$entry/test_controls.py"
# Optional closed-equity node and simulated order tests
dotnet test "$entry/Brake.Tests" -c Release -m:1
python3 -B "$entry/controls.py" --sample --out ../brake-sample
python3 -B "$entry/test_brake.py" --out ../brake-stress
# Historical controls, all 177 archives. Use new output directories.
python3 -B "$entry/controls.py" --cache ../archive-cache --out ../execution --jobs 2
# Original study variants on the same sample
python3 -B "$entry/research.py" --example veto --out ./veto
python3 -B "$entry/research.py" --example atr --out ./atr
python3 -B "$entry/test_research.py"
# Original two-year study. See EXPERIMENTS.md for the extended run.
python3 "$entry/study.py" --cache ../archive-cache --out ../history
```

**Offline example.** The submitted `backtest.json` and raw `result.json` use the sample generator, seed 7, 50,000 starting price, 43,200 minutes from 2025-01-01 00:00 UTC. Compare `sample/session-repair/result.json` excluding `runStarted`, `runFinished` and `elapsedSeconds`. Two runs matched all other fields. There were 10 orders, 3 closed positions, 6 fills, fees of 20.386474 USDT, an ending balance of 100,025.045526 USDT and a maximum drawdown of 36.416273 USDT. The generator has positive drift.

**Plugin runs.** The sample command generates `../brake-sample/brake.json` and `brake-config.json`. Inspect the generated JSON to see how the sizing node connects to the order. The following command runs that generated configuration directly.

```sh
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll --plugins "$entry/Brake/bin/Release/net10.0" backtest --config ../brake-sample/brake-config.json --output ../brake-replay
```

**Baseline boundary tests.** Seven synthetic UTC days exercise two or one prior qualifying closes, a reset at equality and a fresh recovery. Expected buy bars are 3, 3, 5, 3 and 960 on days 2–6. Days 1 and 7 have no entry, including a third close on bar 961. Three account and price combinations exercise each sizing limit.

**Original two-year replay.** The study script fetches 24 [Binance public monthly archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/1m/) or reads cached ZIPs. It checks [SHA-256 hashes](archives.sha256), OHLC bounds and continuity across 1,052,640 minutes. It converts [millisecond and microsecond timestamps](https://github.com/binance/binance-public-data) to the exclusive close in milliseconds. The supplied SIM spot instrument sets a 0.01 price tick, 0.000001 quantity step, 0.000010 minimum and 0.1% maker/taker rates. These are simulation assumptions. No private API or real orders.

Each year gets a separate catalog. An independent candle scan checks every buy timestamp. The script recomputes sizes, reconciles split fills, fees, cash and drawdown, then compares the CSV including fill digests and checks the month-end chart. Inspect `../history/2025/base/session-repair/result.json` for the holdout report. All ten raw reports stay in the output directory.

Codex assisted with strategy design, implementation, execution, testing and documentation.
