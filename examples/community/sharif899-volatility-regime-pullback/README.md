# Volatility Regime Pullback

Original community strategy by Sharif899. Long only. It buys pullbacks only
inside a calm uptrend regime, and otherwise stays flat. This is a backtest
entry, not financial advice and not a live trading recommendation.

## Market and data

- Market: OKX BTC-USDT spot, hourly bars, last price.
- Window: 2024-01-01 00:00 UTC to 2026-12-23 23:00 UTC.
- Rows: 26,112 real public OKX history candles. No synthetic headline data.
- Acquisition: `fetch_okx.py` in this directory calls the OKX public
  `history-candles` endpoint with `instId=BTC-USDT` and `bar=1H`, paging
  backwards with `after`, and writes `timestamp,open,high,low,close,volume`
  with unix millisecond timestamps.
- CSV SHA256 of the file used for the submitted result:
  `af4a45a8509f50a5cd16cbad1ad4678023f38a8ac32eb468278bfe188d3f819c`
- Engine commit: `0cc833d` (Engine 1.0.1, .NET 10).

## Entry conditions, all must hold at the hourly close

1. EMA50 is above EMA200.
2. EMA50 slope over 10 bars is positive.
3. ATR14 divided by close is below 0.01, the calm volatility regime cap.
4. RSI14 crosses up through 40 on this bar and is still below 55.
5. Close is above EMA50.
6. Cooldown and daily loss gates are open. Cooldown is 24 bars after any
   close. Daily realised loss limit is 2 percent of free balance, UTC day.

## Exit and risk

- Market buy, only when flat.
- Position sizing is riskPercent 0.5, so a stop out is sized near 0.5 percent
  of balance, with estimated notional capped at 20 percent of free balance.
- Stop is 2.5 ATR below entry. Target is 2R.
- Trail moves the stop to breakeven after 1R.
- Time stop is 96 bars.
- Starting balance is 100,000 USDT. Fees and fills are the Engine simulated
  venue model using the OKX instrument rates loaded into the catalog. The
  submitted run paid 855.13 USDT in commissions. No credentials, no real
  orders, simulated fills only.

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
python3 examples/community/sharif899-volatility-regime-pullback/fetch_okx.py
dotnet build
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file examples/community/sharif899-volatility-regime-pullback/okx_btcusdt_1h.csv --kind bars --instrument bx-market:v2/OKX/BTC-USDT --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sharif899-volatility-regime-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sharif899-volatility-regime-pullback/backtest.json --output ./reports
```

The fetch script writes `okx_btcusdt_1h.csv` beside itself. The checksum
above identifies the exact CSV used here;
a later fetch can differ if OKX revises history or the window moves.

## Submitted result, check these figures in result.json

Currency is USDT unless stated.

| Figure | Value |
|---|---:|
| Iterations, hourly bars | 26,112 |
| Orders | 66 |
| Positions closed, open | 22, 0 |
| Winners, losers, win rate | 11, 11, 50.0 percent |
| Starting balance | 100,000.00 |
| Ending balance | 103,168.55 |
| Total PnL | 3,168.55, plus 3.17 percent |
| Commissions paid | 855.13 |
| Maximum drawdown | 1,216.55, 1.18 percent |
| Profit factor | 2.04 |
| Sharpe, Sortino | 0.74, 1.49 |
| Expectancy per position | 144.03 |
| Average duration | 21 hours 41 minutes |

Rerunning the same config reproduced every figure above exactly. Only the
run timestamps and elapsed seconds in `result.json` differed.

## Parameter variants, one factor at a time

These variants were run on the same data to show sensitivity, not to claim
an optimum. The submitted defaults were chosen after seeing this table, so
the headline result carries selection bias and should be read that way.
Only 22 closed positions is a small sample.

| Variant | Positions | Win rate | PnL USDT | PnL percent | Fees USDT | Max DD percent | Profit factor |
|---|---:|---:|---:|---:|---:|---:|---:|
| RSI trigger 42, earlier default | 46 | 34.8 | 1,050.01 | 1.05 | 1,806.21 | 2.34 | 1.13 |
| ATR cap 0.007 | 36 | 25.0 | -2,135.07 | -2.14 | 1,390.04 | 2.67 | 0.67 |
| ATR cap 0.015 | 51 | 33.3 | -293.94 | -0.29 | 1,941.10 | 3.09 | 0.97 |
| RSI trigger 45 | 89 | 36.0 | 1,315.50 | 1.32 | 3,528.97 | 3.80 | 1.08 |
| RSI cap 60 | 46 | 34.8 | 1,050.01 | 1.05 | 1,806.21 | 2.34 | 1.13 |
| Stop 2 ATR | 48 | 31.3 | -865.45 | -0.87 | 1,860.72 | 2.42 | 0.89 |
| Stop 3 ATR | 45 | 35.6 | 555.25 | 0.56 | 1,755.52 | 2.71 | 1.06 |
| EMA 34 and 144 | 8 | 25.0 | -255.20 | -0.26 | 311.13 | 1.14 | 0.85 |

Variant rows above use the earlier RSI trigger 42 default except where the
row itself changes it. Losing variants are shown on purpose. An earlier
band entry version without the RSI cross event made 190 positions and lost
14.29 percent with 6,854.42 USDT fees on the same data. The cross event is
the main design change, because it stops the strategy re-entering on every
bar the band merely holds.

## Honest limits

- Past backtest performance does not predict future returns.
- Hourly bars cannot prove intrabar fill quality. Simulated fills, slippage
  and fee models differ from a live OKX account.
- The strategy is long only and will sit out long downtrends by design.
- 22 trades over three years is small. One or two trades move the result.
- Fees are material: 855.13 USDT is about 21 percent of the roughly
  4,023.68 USDT gross profit before commissions. A worse fee tier or
  slippage can erase the edge.
- The 20 percent notional cap can bind before the 0.5 percent risk target
  is reached, so actual risk on some trades is below 0.5 percent. The first
  submitted position was 0.47680123 BTC at 41,958.10, about 20,006 USDT
  notional on a 100,000 USDT account. Sizing uses the same 2.5 ATR stop
  distance as the exit, through the order stop input.
- AI assistance was used to draft and test this entry. Every figure above
  was produced by running the Engine locally on the data described.
