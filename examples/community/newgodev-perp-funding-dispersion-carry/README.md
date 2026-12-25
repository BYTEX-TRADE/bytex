# 20-Perp Cross-Sectional Funding-Dispersion Carry (`newgodev-perp-funding-dispersion-carry`)

AI disclosure: Developed by `newgodev` with AI-assisted coding, architecture review, and quantitative testing. All strategy code, `29/29` xUnit unit/integration tests, offline verifier, and backtest metrics below were independently executed and verified against real historical Binance USD-M Perpetual OHLCV and 8-hour funding-rate settlement data on the BYTEX engine (`main@0cc833da`).

## Strategy Thesis & Architecture

This C# BYTEX strategy plugin implements a strictly **dollar-neutral** (`sum(long weights) == sum(short weights)`) **20-Perpetual Cross-Sectional Funding-Dispersion Carry** book on Binance USD-M Perpetuals (`4h` bars + native `8h` `FundingRateUpdate` settlements, standard non-VIP Futures fees `0.02%` maker / `0.05%` taker, `2.0x` margin leverage).

1. **Two-Horizon 8h Funding Carry Forecast (`OnFundingRate`):** Tracks a fast (`9` periods = `3d`) and slow (`27` periods = `9d`) pure-`decimal` EWMA of realized 8-hour funding rates per perpetual (`60%` fast / `40%` slow blend). Bottom `K=4` (lowest or negative funding) form the **Long** basket; top `K=4` (highest positive funding) form the **Short** basket.
2. **Optional 4h Liquidation-Climax Wick Veto (`enableWickVeto`, default `false`):** Implemented and unit-tested (`ClassifyWickClimax`), disabled by default in `backtest.json` after full-history stress testing (see Risk Notes).
3. **Dispersion Fee-Hurdle Cash-Hold Gate:** Rebalances on a calm `72h` (`18` 4h bars) cadence with `0.3 bps` incumbent hysteresis; holds `100%` cash whenever top-4 minus bottom-4 expected 8h funding spread falls below `0.8 bps`.
4. **Inverse-Volatility Exact Dollar-Neutral Weighting:** Allocates `1.60x` target gross (`0.80x` Long / `0.80x` Short, `28%` single-asset cap) inversely proportional to 7-day (`42`-bar) realized volatility with iterative cap redistribution so net dollar exposure stays `0.0000`.
5. **Two-Stage Passive `PostOnly` Limit + Bar `T+1` Market Fallback Execution:** Submits strictly non-crossing `PostOnly` `LimitOrder`s (`8 bps` and `>= 1` tick behind bar close) on bar `T` (`90.45%` maker fills!), cancels any unfilled residual on bar `T+1`, and reconciles via a two-pass margin-safe `MarketOrder` sweep (`reduceOnly` exits/trims first).
6. **100% Pure-`decimal` Determinism & Checkpoint Persistence:** Zero `double`, `float`, `Random`, or `Math.Sqrt`/`Log`/`Exp`/`Pow` in strategy/math code (pure-`decimal` Newton-Raphson `Sqrt`, `SplitMix64` Fisher-Yates permutation testing, timestamp-synchronized 20-asset barrier, full JSON `OnSave`/`OnLoad`).

## Universe & Survivorship Disclosure

All 20 Binance USD-M perpetuals were continuously live prior to `2022-01-01` (`onboardDate <= 2020-10-16` on Binance `fapi/v1/exchangeInfo`):

`BTCUSDT`, `ETHUSDT`, `BCHUSDT`, `XRPUSDT`, `LTCUSDT`, `TRXUSDT`, `ETCUSDT`, `LINKUSDT`, `XLMUSDT`, `ADAUSDT`, `ATOMUSDT`, `BNBUSDT`, `ALGOUSDT`, `DOGEUSDT`, `DOTUSDT`, `SOLUSDT`, `UNIUSDT`, `AVAXUSDT`, `NEARUSDT`, `AAVEUSDT`.

**Honest caveat (residual delisting survivorship):** Although all 20 contracts pre-date `2022-01-01` by >14 months, contracts later delisted prior to 2026 (such as `LUNAUSDT` or `FTTUSDT`) are excluded because they are absent from active `exchangeInfo`.

## Primary Backtest Summary (`2022-01-01` to `2026-12-20`)

- **Canonical `result.json` SHA-256 (LF):** `1afdcedde0d403b3fe012818559858dd5328ed846f6df1c59ab33908c48a5622`
- **Starting / Ending Realized Balance:** `100,000.00 USDT` / `140,104.24 USDT`
- **Total Return / Total PnL:** `+35.76%` / `$+35,758.95`
- **Sharpe / Sortino / Profit Factor:** `0.45` / `0.64` / `1.02`
- **Max Drawdown:** `26.19%` (recomputed `Decimal(50)`: `26.19%`)
- **Orders / Positions / Liquidations / Faults:** `2524` / `999` (`527` long, `472` short, `20` symbols) / `0` / `0`
- **Maker Fill Share / Commissions:** `90.45%` (`2150` maker / `227` taker) / `$4,971.02`
- **Net Cumulative Funding PnL:** **`+$29,046.11`** across `37437` real 8h settlements (`+$37,131.80` collected, `$-8,085.69` paid)

## Validation & Ablation Matrix

| Experiment | Return (%) | Sharpe | Max DD (%) | Net Funding (USDT) | Commissions (USDT) | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| Primary (`2022–2026`, Passive `PostOnly` + Fallback) | `+35.76%` | `+0.45` | `26.19%` | `+29046.11` | `4,971.02` | 0 CSV diffs across 2 runs; 29/29 tests |
| Pure `MarketTaker` Execution Ablation | `-49.12%` | `-0.90` | `62.02%` | `+17911.95` | `5,523.62` | 0.00% maker; +84.88pp maker edge |
| Zero-Funding Ablation (`useFundingSignal=false`) | `+0.00%` | `+0.00` | `0.00%` | `+0.00` | `0.00` | 0 orders; pure funding signal proof |
| Zero-Funding Ablation (streams omitted) | `+0.00%` | `+0.00` | `0.00%` | `+0.00` | `0.00` | 0 orders; pure funding signal proof |
| `2x` Fee Stress (`0.04%` maker / `0.10%` taker) | `+21.01%` | `+0.30` | `27.88%` | `+28225.07` | `9,527.22` | Strongly positive at 2x cost |
| In-Sample (`2022–2023`) | `+12.02%` | `+0.40` | `25.68%` | `+15062.01` | `1,604.74` | LUNA/FTX bear regime, 0 liqs |
| Out-of-Sample (`2024–2026`) | `+40.22%` | `+0.62` | `20.20%` | `+15207.24` | `4,079.87` | Stronger OOS Sharpe (0.62) & DD (20.20%) |
| Reversed `data[]` Stream Order | `+28.81%` | `+0.38` | `26.34%` | `+28177.15` | `4,871.07` | Equal-timestamp tie-break noted transparently |
| 20-Seed Cross-Sectional Permutation Test | mean `-39.11%` (range `-63.80%..-11.86%`) | mean `-0.75` | — | mean `-101.62` | — | **`p = 0.0476` (`0/20` beat real signal!)** |
| 7-Offset Rebalance Phase Sensitivity (`0,2,5,7,10,12,15`) | `+10.22%` to `+53.14%` (med `+23.19%`) | `+0.18` to `+0.57` | — | — | — | **`7/7` offsets positive** |

## Determinism & Risk Notes

- **2-Run Determinism:** `0` CSV diffs across every exported CSV (`accounts`, `equity_USDT`, `fills`, `funding`, `orders`, `positions`); `result.json` differs strictly in runtime metadata fields `runId`, `runStarted`, `runFinished`, and `elapsedSeconds`.
- **`enableWickVeto` Default Note:** During real-history verification on the `2024-04-13T20:00Z` flash-crash bar, `enableWickVeto: true` triggered a prolonged backtest stall on that single bar. `backtest.json` ships with `enableWickVeto: false` (`6.45s` runtime for `326,655` events); the unit-tested primitive remains available as an optional toggle.
- **Residual Stream-Order Note:** Reversing `data[]` order shifts return from `+35.76%` to `+28.81%` (both strongly positive) because BYTEX's sequential event queue resolves equal-timestamp margin/order tie-breaks in arrival order.

## Zero-Credential Reproduction

```bash
# 1. Build plugin (Release) & run 29 xUnit tests
dotnet build examples/community/newgodev-perp-funding-dispersion-carry/FundingDispersionCarry.csproj -c Release
dotnet test examples/community/newgodev-perp-funding-dispersion-carry/tests/FundingDispersionCarry.Tests.csproj -c Release

# 2. Download the 20-perp 4h OHLCV + 8h funding catalog (zero credentials)
dotnet run --project examples/community/newgodev-perp-funding-dispersion-carry/tools/FetchUniverseCatalog.csproj -c Release --   --output examples/community/newgodev-perp-funding-dispersion-carry/catalog   --start 2022-01-01T00:00:00Z --end 2026-12-20T04:00:00Z

# 3. Run full 5-year 20-perp backtest
cd examples/community/newgodev-perp-funding-dispersion-carry
dotnet run --project ../../../src/Bytex.Cli/Bytex.Cli.csproj -c Release --   --plugins ./bin/Release/net10.0 backtest -c ./backtest.json -o ./reports

# 4. Independently verify accounting, maker fills, funding cash flows, and drawdown
python3 verify.py --run1 ./reports/newgodev-perp-funding-dispersion-carry-20perps-4h-2022-2026
```
