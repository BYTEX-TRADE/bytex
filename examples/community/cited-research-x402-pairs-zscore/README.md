# Relative value on one leg (BTCUSDT against ETHUSDT, 1 minute)

The ratio of two markets is tracked over a rolling window. When the ratio is far from its own
mean, the strategy takes the traded leg in the direction that bets on the ratio coming back, and
closes when it does or when the clock runs out.

This is the cross-market direction: the signal comes from a second instrument, not from a second
indicator on the same bars.

## The idea

BTC and ETH move together most of the time. When one of them stretches against the other, the
stretch usually closes. The measure of "stretched" is a z-score of the ratio over 360 one-minute
bars: how many standard deviations today's ratio sits from the mean of the last six hours.

Only one leg is traded. That keeps the entry rule simple and the execution honest about what it
is: a directional trade with a relative-value filter, not a hedged pair. A hedged version would
hold both legs at opposite sizes and needs a second fill path.

## Market and input

SIM venue, margin account, one-minute last-price bars for BTCUSDT and ETHUSDT. Taker and maker fee
0.1%. Long and short both live. Starting balances 1,000,000 USDT, 10 BTC, 100 ETH.

The data is generated, not downloaded: `gen_pairs.py`, seed 20261221, 6,000 bars per leg from
2025-10-09T08:53:20Z to 2025-10-13T12:52:20Z. ETH returns are 1.05 times the BTC return plus
noise, so the ratio wanders and comes back by construction. That makes this a test of the
mechanics, not evidence about the real spread.

## Rules

- Ratio: close of BTCUSDT divided by close of ETHUSDT, sampled when the BTC bar closes.
- Window: 360 ratios. Mean and population standard deviation over that window.
- Entry long: z at or below -2.5. Entry short: z at or above 2.5.
- Exit: absolute z back inside 0.2, or 480 bars in the trade.
- Size: 0.05 BTC per entry, one position at a time.

## Reproduce

The catalog is built from the two generated CSVs, then the plugin is built and the run is started.

```sh
cat > btcusdt.json <<'JSON'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/SIM/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "pricePrecision": 2,
  "sizePrecision": 5,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.00001",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
JSON

sed 's/BTC/ETH/g' btcusdt.json > ethusdt.json
python3 gen_pairs.py

bytex catalog add-instrument --path ./catalog --file btcusdt.json
bytex catalog add-instrument --path ./catalog --file ethusdt.json
bytex catalog import-csv --path ./catalog --file btc.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --timestamp-format unix_ms
bytex catalog import-csv --path ./catalog --file eth.csv --kind bars \
  --instrument bx-market:v2/SIM/ETHUSDT \
  --candle-series bx-candle:v2/SIM/ETHUSDT/minute/1/last/provider \
  --timestamp-format unix_ms

dotnet build examples/community/cited-research-x402-pairs-zscore/PairsZScore.csproj -o ./plugins/pairs
dotnet run --project src/Bytex.Cli -- --plugins ./plugins/pairs backtest \
  --config examples/community/cited-research-x402-pairs-zscore/backtest.json --output ./reports
```

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK 10.0.405.

## Result

From `result.json`, run `community-pairs-zscore`:

| Figure | Value |
| --- | ---: |
| Orders | 32 |
| Positions closed | 16 |
| Win rate | 56.3% (9 winners, 7 losers) |
| Ending equity | 1,000,092.89 USDT |
| Realized P&L | +92.89 USDT (+0.009%) |
| Commissions | 84.33 USDT |
| Max drawdown | 176.51 USDT (0.02%) |
| Profit factor | 1.29 |
| Sharpe / Sortino | 4.01 / 7.04 |
| Expectancy per trade | 5.81 USDT |
| Average trade duration | 2h 54m |

Gross came to 177.22 USDT across 16 closed trades. Fees took 84.33 of it. The edge is real in
this sample and thin enough that a different fee assumption reverses it.

## What this result is not

- One leg, not two. The position carries BTC's own drift, so part of the P&L is the market, not
  the spread.
- The same parameters on a 120-bar window lose 198.52 USDT over 83 trades: the signal fires far
  more often than the edge survives fees. The 360-bar window was picked after seeing that, on the
  same sample, which is why the number above should be read as a demonstration and not a forecast.
- The data is synthetic with a built-in reversion. Real BTC and ETH spreads can trend apart for
  weeks.

## Files

- `PairsZScore.cs`: the strategy, its config record and the plugin entry point.
- `PairsZScore.csproj`: builds the plugin assembly.
- `gen_pairs.py`: the data generator, seed 20261221.
- `backtest.json`: the runnable configuration.
- `result.json`: the engine's output for that configuration.
