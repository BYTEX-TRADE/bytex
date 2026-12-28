# Session repair

Does waiting for three closes above the UTC open improve the first recovery after a sell-off? On BTCUSDT, waiting skipped 41 losing trades. It saved 822.08 USDT on those dates but cost 974.88 USDT across the 1,185 dates when both rules traded. **Waiting lost an additional 152.80 USDT overall.** These are sums of net differences across independent calendar blocks, without compounding.

[Attribution and skipped dates](EXPERIMENTS.md) · [Annual results](folds.csv) · [BTC, ETH and SOL](markets.csv)

![Three closes vs one by year](attribution.svg)

## Rules

- Use completed one-minute bars. At each UTC boundary, start with the first minute's open. A candle closing at exactly midnight finishes the previous session.
- Remember the lowest price seen so far. Once it is at least 0.30% below the open, count consecutive closes strictly above the open, starting as early as the excursion bar. Equality breaks the streak.
- Buy at market while flat on the third qualifying close, up to and including bar 960. Require at least `confirmBars` bars today so yesterday's streak cannot complete today's signal. Reset the one-shot gate on session start. No second entry that day.
- At signal close P with free USDT B, round down `min(0.05 BTC, 0.05 × B / P, 5000 / P)` to 0.000001 BTC. Cash only, no shorts or leverage. A 0.6% stop implies up to 30 USDT of planned price risk at the sizing reference. Fees, fill prices, gaps and partial execution can raise losses above that figure.
- Stop 0.6% below entry, target 1.2% above. Submit a time exit after 360 bars if still open. The 10% bar volume participation limit can delay completion.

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

**Optional risk controls.** Refusing the first recovery when ATR(14) exceeded 0.15% of price reduced both loss and drawdown in 14 of 15 market-year comparisons. It also traded less. Against the expected result from keeping an equal number of original trades, it improved 10 of 15. Changing the stop to four ATR helped in only five comparisons versus the veto alone. BTC 2025 got worse with either change. The original stays the default so the choices can be checked side by side. [Experiments, risks, heatmap and full reproduction](EXPERIMENTS.md)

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
python3 "$entry/study.py" --boundary --out ./edge-check
# Optional variants on the same sample, each writes its JSON and report.
python3 -B "$entry/research.py" --example veto --out ./veto
python3 -B "$entry/research.py" --example atr --out ./atr
python3 -B "$entry/test_research.py"
# Original two-year study. See EXPERIMENTS.md for the extended run.
python3 "$entry/study.py" --cache ../archive-cache --out ../history
```

**Offline example.** The submitted `backtest.json` and raw `result.json` use the sample generator, seed 7, 50,000 starting price, 43,200 minutes from 2025-01-01 00:00 UTC. Compare `sample/session-repair/result.json` excluding `runStarted`, `runFinished` and `elapsedSeconds`. Two runs matched all other fields. There were 47 orders, 15 closed positions, 30 fills, fees of 128.03521983 USDT, an ending balance of 100,202.71461839 USDT and a maximum drawdown of 118.41147143 USDT. Forcing the high or low first gave identical fills. The generator has positive drift.

**Boundary tests.** Seven synthetic UTC days exercise two or one prior qualifying closes, a reset at equality and a fresh recovery. Expected buy bars are 3, 3, 5, 3 and 960 on days 2–6. Days 1 and 7 have no entry, including a third close on bar 961. Three account and price combinations exercise each sizing limit.

**Historical replay.** The script fetches 24 [Binance public monthly archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/1m/) or reads cached ZIPs. It checks [SHA-256 hashes](archives.sha256), OHLC bounds and continuity across 1,052,640 minutes. It converts [millisecond and microsecond timestamps](https://github.com/binance/binance-public-data) to the exclusive close in milliseconds. The supplied SIM spot instrument sets a 0.01 price tick, 0.000001 quantity step, 0.000010 minimum and 0.1% maker/taker rates. These are simulation assumptions. No private API or real orders.

Each year gets a separate catalog. An independent candle scan checks every buy timestamp. The script recomputes sizes, reconciles split fills, fees, cash and drawdown, then compares the CSV including fill digests and checks the month-end chart. Inspect `../history/2025/base/session-repair/result.json` for the holdout report. All ten raw reports stay in the output directory.

Codex assisted with strategy design, implementation, execution, testing and documentation.
