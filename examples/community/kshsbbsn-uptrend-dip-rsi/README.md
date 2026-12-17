# Uptrend dip buyer (RSI washout)

Long-only mean reversion inside a long-term uptrend. Most RSI dips in a
downtrend are falling knives; this strategy only buys an RSI washout while
price still holds above the EMA(200) trend line, so what is bought is a
correction inside an uptrend, not a trend reversal. The result on two years
of hourly BTC data is negative after fees, and is reported as-is below.

## Market and timeframe

BTCUSDT spot, 1-hour candles (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`
in the simulated venue; the bars themselves are real Binance spot history,
see Data).

## Entry

All true on a bar close, while flat (one position at a time):

- Close > EMA(200) — long-term uptrend.
- RSI(14) < 35 — short-term washout.

Market buy. An earlier draft used EMA(50) with RSI < 30; on this dataset that
combination never occurs (minimum RSI while above EMA(50) was 38.1), which is
why the trend filter is EMA(200) and the washout threshold is 35.

## Exit (`risk.exit`)

- Stop: below the 20-bar swing low (`level.range`, current bar excluded),
  buffered by a further 0.5 × ATR(14).
- Target: 1.5R.
- Time stop: 48 bars (two days at this timeframe) — a dip that has not
  bounced in two days is treated as a failed thesis.

## Sizing and risk

- `riskPercent` 0.5% of balance per trade, measured against the swing-low
  stop, with a `maxPercentOfBalance` ceiling of 10% so a very close stop
  cannot turn small risk into a huge position.
- Long-only spot, no leverage, no averaging down.

## Data

Real Binance spot BTCUSDT 1-hour klines, 2024-01-01 00:00 UTC to
2025-11-30 23:00 UTC, 16,800 bars, no gaps. Monthly archives from the free
public Binance Vision dataset:

```sh
for y in 2024 2025; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  [ "$y$m" -le 202511 ] && curl -sSL -O \
    https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$y-$m.zip
done; done
```

The monthly CSVs were merged into one file with header
`timestamp,open,high,low,close,volume`, timestamps normalised to microseconds
(2024 files are milliseconds, 2025 files microseconds), duplicates removed.
Merged file: `btcusdt-1h-2024-01_2025-11.csv`,
SHA-256 `5413198bc17f12f7b627e52ebf717dd7f3659464d3e8c54f3a191f9e0d4c0cc8`.
The bars are imported under the SIM instrument so the simulated venue can
trade them; the price history itself is Binance's.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405.
From the repository root:

```sh
dotnet build
# instrument definition for SIM/BTCUSDT (writes 10 sample minute bars; delete catalog/bars after)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
rm -rf catalog/bars
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h-2024-01_2025-11.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_us
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kshsbbsn-uptrend-dip-rsi/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kshsbbsn-uptrend-dip-rsi/backtest.json \
  --output ./reports
```

`backtest.json` starts with 100,000 USDT, cash account, netting,
`ohlcPath` bar execution, maker/taker fees from the instrument definition
(0.1% maker, 0.1% taker). The engine writes
`reports/kshsbbsn-uptrend-dip-rsi/result.json`; the copy in this directory is
that file from the run below. Re-running reproduced every figure exactly
(orders, positions, ending balance identical).

## Result (honest, negative)

From `result.json`, USDT account, 2024-01-01 to 2025-11-30:

| Figure | Value |
| --- | --- |
| Orders / closed positions | 237 / 79 |
| Win rate | 32.9% (26 winners, 53 losers) |
| Starting → ending balance | 100,000.00 → 98,762.38 USDT |
| Net PnL | −1,237.62 USDT (−1.24%) |
| Commissions | 1,572.40 USDT |
| Max drawdown | 2,705.56 USDT (2.67%) |
| Profit factor | 0.70 |
| Sharpe / Sortino | −0.70 / −1.01 |
| Average position duration | 3h 39m |

Gross of fees the strategy made about +335 USDT; the 0.1% taker fee on
frequent, short-lived positions is what sinks it. Average duration under
four hours means exits are mostly stop/target hits, not the 48-bar time stop.

## Risks and limitations

- Parameters (EMA 200, RSI 35, 0.5 ATR buffer, 1.5R) are principled starting
  points, not the result of an optimisation sweep; no edge is claimed.
- One market, one timeframe, one two-year window that was mostly a bull
  market — exactly the regime this strategy is designed for, and it still
  lost money after fees.
- Bar-based fills (`ohlcPath`) are an approximation; intrabar stop/target
  ordering can differ live.
- A 10% position ceiling with 0.1% taker fees means each round trip costs
  roughly 0.2% of position value before any edge; lower-fee venues or fewer,
  larger-R trades would change the picture, but that is not what was tested.

AI disclosure: AI tools assisted in drafting this strategy document and
README; validation and backtest results above were run and verified by the
participant before submitting.
