# Night Shift Pullback

An original trend-filtered pullback strategy by Wahyuff81, named after a
factory worker's routine: work during the day, check the market at night.
Instead of chasing breakouts, it only buys a pullback that has already
reclaimed its short-term average while the larger trend is still up.

This is an educational backtest example, not financial advice. The reported
run lost money; the figures below are the honest engine output.

## Rules

- Market: BTC-USDT spot on OKX (`bx-market:v2/OKX/BTC-USDT`), 15-minute bars.
- Trend filter: EMA 50 above EMA 200.
- Entry: bar close crosses back above EMA 20 while the trend filter is on,
  only when flat. Market order.
- Sizing: 10% of balance per entry (`percentOfBalance`, parameter
  `sizePercent`).
- Protection (`risk.exit`): stop anchored at the last confirmed swing low
  (strength 3) minus 0.5 × ATR(14); target at 2R. No trailing stop.
- Parameters: `pullbackEma` 20, `trendFast` 50, `trendSlow` 200,
  `sizePercent` 10.

## Data

- Source: OKX public REST `GET /api/v5/market/history-candles`
  (`instId=BTC-USDT`, `bar=15m`), no API key. Only confirmed candles
  (`confirm=1`) were kept.
- Window: 6,999 bars, 2026-10-03T03:30:00Z to 2026-12-15T01:00:00Z.
- CSV used for the run (`timestamp,open,high,low,close,volume`, unix ms)
  SHA-256: `d00a7024e881781b84a8e6b38a24b10c113436fd0bd3aa2cec95d6bce20dc7bc`.
  The CSV itself is not redistributed here; `fetch-data.py` in this
  directory re-downloads the same window from OKX. Note OKX may revise or
  age out old candles, so a later fetch can differ; the checksum identifies
  the exact file behind `result.json`.
- Starting balance: 100,000 USDT, cash account, venue OKX. Fees and fills
  are the engine defaults for the OKX instrument definition fetched into
  the catalog (taker fills in the report).

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
python3 examples/community/wahyuff81-night-shift-pullback/fetch-data.py btc-usdt-15m-okx.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc-usdt-15m-okx.csv --kind bars --instrument bx-market:v2/OKX/BTC-USDT --candle-series bx-candle:v2/OKX/BTC-USDT/minute/15/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/wahyuff81-night-shift-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/wahyuff81-night-shift-pullback/backtest.json --output ./reports
```

The engine writes `reports/night-shift-pullback/result.json`; the copy in
this directory is that file from the run below. Engine commit:
`a0e400c3438e29dd0839bca6b081491c097606b2`.

## Reported result (check these in `result.json`)

| Figure | Value |
| --- | --- |
| Bars / iterations | 6,999 |
| Orders | 132 |
| Fills | 88 |
| Positions | 44 (44 closed, 0 open) |
| Win rate | 25.0% (11 winners, 33 losers) |
| Starting balance | 100,000 USDT |
| Ending balance | 97,926.08 USDT |
| Realized PnL | −2,073.92 USDT (−2.07%) |
| Commissions | 846.38 USDT |
| Max drawdown | 2,402.03 USDT (2.40%) |
| Profit factor | 0.44 |

The window was mostly a downtrend (BTC fell from ~86k to ~46k USDT in the
data), so a long-only pullback strategy with a 2R target kept getting
stopped out; fees were about 41% of the loss. That is the result as run —
no parameter search was done against this window beyond choosing the
10% sizing.

AI use: an AI assistant helped read the docs, draft the document and run
the commands; every figure above comes from actually running the engine
on the data described.
