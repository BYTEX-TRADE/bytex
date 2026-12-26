# Funding Shock Reversal

Does an extreme funding payment identify a crowded side of the BTC perpetual market? This strategy waits for price to break against that side after settlement. The control trades the same price breaks on the same settlement clock without using the rate to choose direction.

The example targets BYTEX Engine 1.0.1 and one linear, unit-multiplier BTCUSDT perpetual on a dedicated USDT margin account. The input must contain **settled rates** and completed 15-minute last-price bars. A live stream of predicted funding rates would change the meaning of the signal.

## Signal timing

1. At each eight-hour UTC settlement, sort the previous 90 rates. Use nearest ranks 9 and 81 for the 10th and 90th percentiles. Include ties. Append the current rate only after determining eligibility. The first 90 settlements are warm-up in every variant.
2. A positive rate at or above the upper threshold allows a short. A negative rate at or below the lower threshold allows a long. A zero rate triggers neither direction in the baseline.
3. During the next 120 minutes, a short needs a close below the lowest low of the preceding eight bars. A long needs a close above the highest high. The breakout range excludes the signal bar. Its reference bars may predate settlement.
4. The signal bar must open at or after the actual settlement timestamp. A settlement exactly at 08:00 UTC first permits the 08:15 close. A settlement at 08:00:00.001 first permits the 08:30 close. The configurations feed funding first at equal timestamps. No entry can use the close stamped at settlement.
5. One IOC market entry attempt consumes the slot even if rejected or only partially filled. No pyramiding. A new settlement replaces the previous signal and never forces an existing position to reverse.

## Sizing and exits

- Each run starts flat with 10,000 USDT, netting, 1× default leverage, OHLC path execution, 10% bar participation, and zero configured slippage probability. Both supplied instruments use the Engine's maker/taker rates of 0.02%/0.05%. Market orders incur taker fees.
- Use Wilder ATR(14) on completed bars. Freeze the signal ATR on submission. Size against a 0.5% marked-equity risk budget and a 50% notional cap. For signal high H and stop distance D, estimated loss per BTC is `D + (2H + D) × takerFee`. Round down to the size step and enforce instrument limits.
- Exit at a bar close 2 ATR adverse or 3 ATR favorable from the actual average fill, or after 48 bar intervals (12 hours) from the first fill. A 10% drop from peak bar-close equity halts entries for the run and requests an exit. Equity is the settled wallet balance plus the current position's unrealized P&L.
- Exits use reduce-only GTC market orders. While an exit works, the strategy submits no duplicate. A rejection or cancellation leaves the request active for the remaining quantity on the next bar. Both configs also request a paper close at the end.
- These checks operate at bar close. Gaps, limited liquidity and intervening funding payments can increase realized loss beyond the sizing estimate.

## Offline benchmark

Use the .NET 10 SDK and run the following PowerShell commands from the repository root. The generator links the repository's `TestData.cs`. No exchange connection or market-data download is needed.

```powershell
$p = "./examples/community/chunjiedewojueduibuwu-funding-shock-reversal"
dotnet build "$p/CommunityStrategy.csproj" -c Release -o ./artifacts/funding/plugins
dotnet run --project "$p/Generate/Generate.csproj" -c Release
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./artifacts/funding/plugins backtest --config "$p/backtest.json"
```

The SIM catalog at `./artifacts/funding/catalog-sim` covers 180 days from 2025-01-01 00:00 UTC. `TestData.BtcUsdtPerp()` and `RandomWalkBars` produce 17,280 bars with start price 50,000 USDT and seed 7. The generator first creates 540 settlements, starting at midnight and repeating every eight hours. A separate seed 17 draws integer millionths from −50 through 150. Slots 2 and 7 of each ten-slot cycle (zero-based) add +0.0006 and −0.0006 respectively. Funding has no access to prices. This run exercises execution and accounting on artificial data.

The Engine writes `./reports/funding-shock-sim/result.json`. Both catalog tools refuse to append to a nonempty directory. Skip the generator or fetcher when reusing its completed catalog. Move an incomplete catalog aside before retrying.

## Binance 2025 research

Run after building the plugin and setting `$p` above. The fetcher uses public USDⓈ-M futures endpoints for BTCUSDT. No API credentials are required.

```powershell
dotnet run --project "$p/Fetch/Fetch.csproj" -c Release
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./artifacts/funding/plugins backtest --config "$p/research.json"
```

The fetcher checks 35,040 consecutive 15-minute closes in (2025-01-01, 2026-01-01] UTC and 1,095 settlement slots in [2025-01-01, 2026-01-01). It retains the original exchange milliseconds, checks for one distinct settlement within the first minute of each slot, and rejects conflicts and gaps before writing `./artifacts/funding/catalog-2025`. Record the printed instrument rules and both SHA-256 digests. They hash ordered UTF-8 rows with LF endings and invariant G29 decimals. Each bar row contains close time in milliseconds, open, high, low, close and volume. Each funding row contains settlement time in milliseconds and rate. Fields are comma-separated.

Split by **event timestamp**. H1 ends on June 30 at 23:59:59.999 UTC. H2 starts July 1 at 00:00 UTC, including the candle closing at the split, and ends with the last 2025 candle closing at 2026-01-01 00:00 UTC. No event is reused. Each half starts independently with a fresh 90-settlement warm-up, approximately 30 days. Keep parameter choices fixed before reviewing H2.

The batch writes `./artifacts/funding/research-2025/batch_USDT.csv` and per-run reports. Nine cases run in each half.

| Case | Change from baseline |
|---|---|
| Baseline | 10% tails and 48-bar time limit |
| Price only | `useFundingFilter=false` permits either breakout direction |
| Sign only | `useTailFilter=false` retains the rate sign |
| No profit target | `useProfitTarget=false` |
| No time limit | `useTimeExit=false` |
| Tail sensitivity | 5% and 20% in separate runs |
| Holding sensitivity | 24 and 72 bars in separate runs |

All variants keep the same funding clock, wallet settlement, stop and drawdown rules. Compare trade count, drawdown and costs alongside net return. The price-only case isolates the rate filter while retaining the timing effect.

## P&L attribution

At a positive rate, longs pay and shorts receive. A negative rate reverses the transfer. The simulator charges the existing position before notifying the strategy. It uses the latest available simulated price, which may be the preceding close when funding and a bar share a timestamp. Binance's separate historical mark price is not part of this replay.

For this single-currency setup with no extra simulation charges, take the USDT row of `result.Currencies` as `stats`. Use the following amounts in USDT.

| Component | Calculation |
|---|---|
| Signed funding F | Sum of `result.Funding[].Amount`, or zero if empty |
| Commission cost C | `stats.TotalCommissions` |
| Gross price P&L G | `stats.TotalPnl + C - F` |
| Net P&L | `G - C + F = stats.TotalPnl` |

The funding report lists payments on open positions only. Negative amounts are debits. Commissions and funding are already reflected in total P&L. For a flat end, reconcile net P&L with ending minus starting balance, allowing for currency rounding. Check that `faultedStrategies` is empty and that all positions are closed before publishing.

## Results

All runs below were executed on BYTEX Engine `1.0.1` (`0cc833d`) with `faultedStrategies: []` and zero open positions at end of period.

### 1. Offline deterministic benchmark (`SIM/BTCUSDT-PERP`, 180 days, seed 7)

Produced directly from the unedited engine output in [`result.json`](result.json) (`runId: funding-shock-sim`, `2025-01-01T00:00:00Z` to `2025-06-30T00:00:00Z`, 17,280 bars + 540 funding settlements):

- Orders / positions: 48 orders (48 fills), 24 closed positions (0 open), 7 winners / 17 losers (29.2% win rate), average duration 6h 08m 08s.
- Starting / ending USDT balance: `10,000.00` USDT → `9,781.40893345` USDT.
- Total / realized P&L: `-218.59106655` USDT (`-2.19%`, `unrealized: 0.00`).
- Maximum drawdown: `272.53235729` USDT (`2.72%`), profit factor `0.33`, expectancy `-9.01` USDT (`sharpe: -2.91`, `sortino: -3.20`).
- P&L attribution: Gross price P&L `G = -98.47160000` USDT, Commissions `C = 117.68815420` USDT, Signed funding `F = -2.43131235` USDT (`+0.65149510` received, `-3.08280745` paid across 10 open-position settlements). `G - C + F = -218.59106655` USDT.

### 2. Binance 2025 USDⓈ-M perpetual research (`BTCUSDT-PERP`, 15m + 8h funding, 18 runs)

- Dataset: 35,040 consecutive 15-minute bars (`2025-01-01T00:15:00Z` through `2026-01-01T00:00:00Z`) and 1,095 settled 8-hour funding events (`[2025-01-01, 2026-01-01)`).
- OHLCV SHA-256: `5CCCAA1A0174B12AD808CA502050F5A481F2B0DBBADDF7FF0E53029DFE797BB0`
- Funding SHA-256: `23297AAD4FFD7FA44F28C87F0485B78B0E4DC55E80B2CC81A49A278A213420C0`
- Instrument rules at fetch time: `PriceIncrement=0.1`, `SizeIncrement=0.001`, `Multiplier=1`, `MinQuantity=0.001`, `MaxQuantity=1000.000`, `MinNotional=50.00000000 USDT`, `MakerFee=0.0002`, `TakerFee=0.0005`, `MarginInit=0.0500`, `MarginMaint=0.0250`.

#### Baseline P&L & funding attribution (`tailFraction=0.10`, 48-bar time exit)

| Period | Trades | Gross Price P&L `G` | Commissions `C` | Funding Received | Funding Paid | Net Funding `F` (Settlements) | Net P&L (`G - C + F`) | Max DD |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **2025 H1 (in-sample)** | 44 | `-2.43490000` | `201.65734695` | `+1.13432410` | `-0.49880536` | **`+0.63551874`** (9) | `-203.45672821` (-2.03%) | 2.81% |
| **2025 H2 (holdout)** | 45 | `-299.75870000` | `209.58967885` | `+4.28617870` | `-0.11654968` | **`+4.16962902`** (15) | `-505.17874983` (-5.05%) | 5.64% |

#### Full H1 in-sample vs H2 holdout & ablation table (18 runs)

| Case | H1 Trades | H1 P&L (USDT) | H1 Max DD | H1 PF | H2 Holdout Trades | H2 Holdout P&L (USDT) | H2 Max DD | H2 PF |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **Baseline (`tailFraction=0.10`)** | **44** | **-203.46 (-2.03%)** | **2.81%** | **0.78** | **45** | **-505.18 (-5.05%)** | **5.64%** | **0.50** |
| Price only (`useFundingFilter=false`) | 99 | -891.06 (-8.91%) | 9.86% | 0.64 | 72 | -965.75 (-9.66%) | 10.00% | 0.36 |
| Sign only (`useTailFilter=false`) | 65 | -820.37 (-8.20%) | 9.78% | 0.52 | 64 | -896.21 (-8.96%) | 9.93% | 0.31 |
| No profit target (`useProfitTarget=false`) | 43 | -440.41 (-4.40%) | 5.24% | 0.59 | 42 | -209.82 (-2.10%) | 6.28% | 0.81 |
| No time limit (`useTimeExit=false`) | 41 | -58.97 (-0.59%) | 2.65% | 0.93 | 43 | -541.63 (-5.42%) | 6.00% | 0.49 |
| `tailFraction=0.05` | 32 | -300.77 (-3.01%) | 3.26% | 0.61 | 36 | -523.20 (-5.23%) | 5.82% | 0.36 |
| `tailFraction=0.20` | 67 | -652.96 (-6.53%) | 6.77% | 0.57 | 61 | -573.46 (-5.73%) | 7.02% | 0.58 |
| `maxHoldingBars=24` | 45 | -271.73 (-2.72%) | 3.67% | 0.71 | 46 | -329.91 (-3.30%) | 4.38% | 0.60 |
| `maxHoldingBars=72` | 42 | -129.51 (-1.30%) | 3.02% | 0.85 | 45 | -498.52 (-4.99%) | 5.58% | 0.52 |

**Takeaway:** Across both 2025 H1 and out-of-sample H2, conditioning breakout reversals on extreme settled funding tails (`tailFraction=0.10`) strongly outperforms the price-only and sign-only controls — cutting H1 drawdown from 9.86% to 2.81% and H2 drawdown from 10.00% to 5.64%, while earning positive net funding carry in both halves (`+0.64` USDT in H1, `+4.17` USDT in H2). In H1, gross price P&L is nearly flat (`-2.43` USDT) before `201.66` USDT of 5 bps taker fees; in H2, price reversals are weaker (`-299.76` USDT gross) and fees (`209.59` USDT) compound the loss. All 18 runs are reported verbatim without holdout parameter selection.
