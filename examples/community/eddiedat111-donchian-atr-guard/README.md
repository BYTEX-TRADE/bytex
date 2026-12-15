# Donchian breakout with an ATR risk guard

A long-only C# strategy for daily BTC/USDT bars. The entry rule is the old
Donchian one. What I wanted to check was the sizing: a fixed trade size risks
a different amount every time volatility changes, so this strategy sizes each
position from its stop distance and logs the numbers behind every decision.

## Rules

- Entry: the close breaks above the highest high of the previous 20 bars.
  The channel excludes the current bar.
- Exit: the close falls below the lowest low of the previous 10 bars, or
  reaches a stop 2 ATR(14) under the signal close, whichever comes first.
- Size: 1% of equity divided by the stop distance. Equity is the starting
  100,000 USDT plus realized PnL. One position may never exceed 50% of
  equity in notional.
- Kill switch: if realized equity falls 15% below the starting equity, the
  strategy closes any position and refuses every later entry.
- Every entry, exit, fill and refusal is one `RISK_AUDIT` log line with the
  close, channel, ATR, stop, equity and both quantity figures, so the guard
  can be checked from the log without reading the code.

The parameters are the conventional ones (20/10, ATR 14, 2 ATR stop, 1% risk)
and were fixed before the run. Nothing was tuned on this window.

## Result

`result.json` is the engine's own output for BTCUSDT daily bars,
2022-01-01 to 2025-12-31, 1,461 bars, starting from 100,000 USDT cash:

| Figure | Value |
| --- | --- |
| Ending balance | 114,686.62 USDT (+14.69% over four years) |
| Max drawdown | 6,669.33 USDT (5.79%) |
| Positions | 23 closed, 0 open; 8 winners, 15 losers |
| Orders / fees | 46 orders, 796.13 USDT commissions |
| Profit factor | 2.03 |
| Sharpe | 0.53 |

Fees are the instrument's 0.1% maker/taker rates in
`instrument-btcusdt.json`. Bar execution is `ohlcPath`. Seven exits were the
ATR stop and sixteen were the Donchian exit. The notional cap and the kill
switch never triggered in this window, so I checked them separately.
`guard-verification.json` runs the same data with 10% risk, a 5% notional cap
and a 0.2% kill switch. The log in `guard-verification.log` shows the first
entry cut from 2.32642 to 0.11405 BTC (`capped=True`), then the kill switch
halting the strategy after that trade lost 388.76 USDT. One position in four
years is the expected result for limits that tight.

Read the return with the drawdown. Risking 1% per trade kept positions small,
so four years that included a large BTC rally produced 14.69%. That trade-off
is the point of the example, and it is also why the number is not a claim
about future returns.

Two limits matter. Market orders submitted from `OnBar` fill at the signal
bar's close in this configuration, which is kinder than waiting for the next
open. No extra slippage model is configured beyond the engine defaults.

## Reproduce it

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405,
Ubuntu 24.04 x64. Data comes from Binance public market data, no account or
key. The fetched file had SHA-256
`dc1d23ed03af22a7d20b10bf4592492d683814ea6ac0301eb7886fd6f84197bf`.
The CSV is not committed; `fetch-data.py` downloads the same fixed window and
prints its checksum.

From the repository root:

```sh
dotnet build src/Bytex.Cli
dotnet build examples/community/eddiedat111-donchian-atr-guard/DonchianAtrGuard.csproj
mkdir -p plugins/donchian-atr-guard
cp examples/community/eddiedat111-donchian-atr-guard/bin/Debug/net10.0/DonchianAtrGuard.dll plugins/donchian-atr-guard/

python3 examples/community/eddiedat111-donchian-atr-guard/fetch-data.py \
  examples/community/eddiedat111-donchian-atr-guard/btcusdt-1d-2022-2025.csv

dotnet run --no-build --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-donchian-atr-guard \
  --file examples/community/eddiedat111-donchian-atr-guard/instrument-btcusdt.json

dotnet run --no-build --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-donchian-atr-guard \
  --file examples/community/eddiedat111-donchian-atr-guard/btcusdt-1d-2022-2025.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider \
  --timestamp-format unix_ms

dotnet run --no-build --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/eddiedat111-donchian-atr-guard/backtest.json \
  --output ./reports-donchian-atr-guard
```

I ran the backtest twice. The two `result.json` files were identical apart
from run timestamps and elapsed time.

## AI use

Yes. I used AI tools to write this strategy and README, then built it, ran
the backtest twice and checked the figures against the engine output before
submitting.
