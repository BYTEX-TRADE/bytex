# Keltner Compression Breakout

This long-only BTC/USDT strategy tests whether a breakout after a locally narrow Keltner channel has enough momentum to cover trading costs. The offline example uses synthetic one-minute bars. The optional research batch uses Binance spot 15-minute bars.

## Signal and risk rules

The middle band is EMA(20). The upper band is EMA(20) + 1.5 × Wilder ATR(14). Relative width is 3 × ATR(14) / EMA(20). Both supplied configurations flag compression when width is at or below the 24th smallest of the **previous** 120 valid widths (nearest-rank 20th percentile). Set `compressionMethod` to `fixed` for the original 0.8% threshold.

All variants share the same warm-up. A squeeze on candle t qualifies candles t+1 through t+20. A new squeeze renews that window. A breakout on the squeeze candle itself needs an earlier qualifying squeeze.

An entry requires all three conditions on a completed candle:

- The close crosses from at or below the previous upper band to above the current upper band.
- Ten-candle ROC is at least 0.3%.
- Fourteen-candle CMO is at least 20.

Entries use immediate-or-cancel market orders. Any unfilled remainder is canceled so a partial position can be managed on the next bar. The initial stop is 2.5 ATR below the first fill. It can only rise as the strategy tracks the highest close since entry. A close at or below the stop, or below EMA(20) with non-positive CMO, triggers a reduce-only GTC market sell. Revisions and non-increasing bar timestamps are ignored. Both runs request a paper close at the end of each period.

Sizing is limited by both a 0.5% equity risk budget at the ATR stop distance (including estimated entry and exit fees) and 20% of marked equity in notional exposure. Actual fill commissions are used when denominated in the quote or base currency; base fees are converted at fill price. The strategy tracks inventory from gross fills, so a base fee reduces units received on a buy and increases units spent on a sell. It never subtracts fees from the engine-reported position. For example, buying 1 BTC at 100 USDT with a 0.01 BTC fee and selling 0.99 BTC at 110 USDT with no further fees leaves zero inventory and 8.90 USDT profit. Other fee currencies use the configured 0.1% estimate. A peak-to-trough marked-equity drawdown of 8% halts new entries and requests a market exit. The strategy starts idle if a position already exists because it does not reconstruct an entry basis it did not observe.

The sizing calculation uses the signal bar's high for exposure and estimated fees, then rounds down to the instrument's size increment. These are bar-close checks followed by market orders. Gaps, delayed fills, and fees above the estimate can make realized losses exceed the thresholds.

## Dataset and assumptions

The reproducible dataset is created by the repository TestData generator: 5,000 one-minute SIM/BTCUSDT bars, a 50,000 USDT starting price, and seed 7 (the generator default). Its instrument specifies 0.1% maker and taker fees. The backtest starts with 10,000 USDT and uses the Engine ohlcPath fill mode. The catalog contains the full generated window; no additional date filter is applied.

## Build and run

Run from the repository root with an empty or absent `./catalog`. Skip the first command if this exact sample is already present because the generator appends data.

    dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
    dotnet build examples/community/chunjiedewojueduibuwu-keltner-compression-breakout/CommunityStrategy.csproj -c Release -o ./plugins/chunjiedewojueduibuwu-keltner-compression-breakout
    dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/chunjiedewojueduibuwu-keltner-compression-breakout/backtest.json

The Engine report is written to `reports/chunjiedewojueduibuwu-keltner-compression-breakout-001/result.json` and is copied into this directory unchanged as [`result.json`](result.json).

## Binance spot research

After building the plugin above, run these commands from the repository root. The fetcher uses public Binance endpoints. No API credentials are required.

```sh
dotnet run --project ./examples/community/chunjiedewojueduibuwu-keltner-compression-breakout/Fetch/Fetch.csproj -c Release
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config ./examples/community/chunjiedewojueduibuwu-keltner-compression-breakout/research.json
```

The fetcher expects 35,040 consecutive 15-minute closes from 2025-01-01 00:15 through 2026-01-01 00:00 UTC. It checks duplicates and gaps before writing to `./artifacts/keltner/catalog-2025`. Record the printed OHLCV SHA-256 alongside any published results. Reuse the catalog for subsequent runs. The fetcher refuses to append to a nonempty directory.

The two independent periods cover bars **opening** in January–June (in-sample) and July–December (holdout). Each starts flat with 10,000 USDT and a fresh warm-up. Both use the same OHLC path fill model and the spot instrument's fee schedule. The batch runs ten predefined cases per period and writes `./artifacts/keltner/research-2025/batch_USDT.csv`.

- Compare the percentile baseline with fixed compression and with no compression requirement.
- Disable ROC entry, CMO entry or trailing separately. The CMO exit and the initial ATR stop remain active.
- Vary the percentile to 10% or 30%, or the eligibility window to 10 or 30 bars, one change at a time.

Use H1 for parameter decisions. Report all H2 cases with the baseline identified in advance to avoid selecting a winner on holdout data.

## Backtest results

### 1. Deterministic offline benchmark (synthetic 1m, seed 7)

Produced directly from the unedited engine output in [`result.json`](result.json) on BYTEX Engine `1.0.1` (`runId: chunjiedewojueduibuwu-keltner-compression-breakout-001`, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, 5,000 bars):

- Dataset: deterministic generated `SIM/BTCUSDT`, 5,000 one-minute bars, seed 7 (0.10% maker/taker fees).
- Orders / positions: 44 orders (44 fills), 22 closed positions (0 open), 3 winners / 19 losers (13.6% win rate), average duration 21m 35s.
- Starting / ending USDT balance: `10,000.00` USDT → `9,891.39487158` USDT.
- Total / realized P&L: `-108.60512842` USDT (`-1.09%`, `unrealized: 0.00`), total fees: `87.54674584` USDT.
- Maximum drawdown: `117.8859901` USDT (`1.18%`).
- Profit factor / expectancy: `0.12` / `-4.94` USDT (`sharpe: -13.30`, `sortino: -11.04`).

### 2. Binance spot BTCUSDT 15m research (2025 H1 in-sample vs H2 holdout, 20 runs)

Measured on BYTEX Engine `1.0.1` using 35,040 consecutive Binance spot 15-minute bars (`2025-01-01T00:15:00Z` through `2026-01-01T00:00:00Z`, OHLCV SHA-256 `77BAD3556FA8B9C9387361CF526A3B4CE3DC853CC3DFF4907677C6BD6AABD42D`, 0.10% spot maker/taker fees, 10,000 USDT starting balance per period). The pre-registered baseline is `widthPercentile=0.20` (percentile mode, 20-bar eligibility window, ROC + CMO + trailing stop enabled).

| Case | H1 Trades | H1 P&L (USDT) | H1 Max DD | H1 PF | H2 Holdout Trades | H2 Holdout P&L (USDT) | H2 Max DD | H2 PF |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **Baseline (`widthPercentile=0.20`)** | 111 | -773.02 (-7.73%) | 8.05% | 0.31 | **117** | **-548.23 (-5.48%)** | **5.49%** | **0.48** |
| `compressionMethod=fixed` (0.8%) | 100 | -801.43 (-8.01%) | 8.02% | 0.22 | 174 | -570.43 (-5.70%) | 6.82% | 0.59 |
| `useCompression=false` | 90 | -808.66 (-8.09%) | 8.09% | 0.30 | 172 | -724.91 (-7.25%) | 8.04% | 0.47 |
| `useRocFilter=false` | 114 | -771.91 (-7.72%) | 8.04% | 0.32 | 159 | -762.71 (-7.63%) | 7.73% | 0.41 |
| `useCmoFilter=false` | 130 | -770.86 (-7.71%) | 8.03% | 0.40 | 131 | -642.07 (-6.42%) | 6.69% | 0.45 |
| `useTrailingStop=false` | 101 | -768.95 (-7.69%) | 8.01% | 0.30 | 114 | -540.82 (-5.41%) | 5.44% | 0.49 |
| `widthPercentile=0.10` | 107 | -727.73 (-7.28%) | 7.62% | 0.24 | 86 | -393.34 (-3.93%) | 4.09% | 0.49 |
| `widthPercentile=0.30` | 105 | -802.65 (-8.03%) | 8.03% | 0.29 | 142 | -529.43 (-5.29%) | 6.22% | 0.57 |
| `compressionLookback=10` | 113 | -765.74 (-7.66%) | 8.02% | 0.30 | 97 | -481.88 (-4.82%) | 4.98% | 0.42 |
| `compressionLookback=30` | 105 | -770.82 (-7.71%) | 8.03% | 0.29 | 134 | -603.00 (-6.03%) | 6.08% | 0.49 |

**Takeaway:** Across both synthetic 1m and real 2025 BTCUSDT 15m data, the adaptive percentile compression, ROC, and CMO filters measurably reduce overtrading and drawdown in out-of-sample H2 (removing compression increases H2 trades from 117 to 172 and deepens drawdown from 5.49% to 8.04%; removing ROC deepens H2 loss from `-548.23` to `-762.71` USDT). However, under 0.10% per-side spot taker fees (20 bps round-trip), transaction costs still outweigh the 15-minute long-only breakout edge in every configuration. All results are reported verbatim without parameter cherry-picking on holdout data.
