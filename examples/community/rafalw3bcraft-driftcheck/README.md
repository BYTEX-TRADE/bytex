# DriftCheck

Two 24-minute moves can both gain 2.4%. Should one large jump count as the same signal as 24 small gains? This C# example tests that question with a single switch, the maximum share of upside variation attributable to one bar.

## Rules

Use completed one-minute BTC/USDT bars on SIM. For the last 24 simple close-to-close returns, let T be the sum of squared returns, U the sum of squared positive returns and M the largest squared positive return. Flat windows have zero upside share.

- Buy 0.01 BTC at market when flat, with a gain of at least 0.30% over the window, U/T ≥ 65% and M/U ≤ 25%. No entry when U or T is zero. Use 1.0 for the cap to disable the last condition.
- Exit at a close 0.60% below average fill or worse, U/T ≤ 45%, or 36 bars after opening. A gap resets the window and requests an exit. Revisions and duplicate timestamps do not advance the window.
- Orders are immediate-or-cancel. Open and in-flight orders block new orders. A partial exit is retried on later bars. Wait six complete bars after closing, denial or rejection before re-entry. Cancel orders and request liquidation on stop.
- The close threshold is not a guaranteed fill price. This example is restricted to the SIM instrument. It uses decimal arithmetic, netting and a cash account with 10,000 USDT, no initial BTC, OHLC-path simulation, the default 10% bar volume limit, 0.10% taker fees and no additional slippage model.

## Reproduce the submitted run

Run from the repository root in Bash with .NET 10. Tested on Debian 13 using SDK 10.0.405 at engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. Use a fresh catalog. The examples generator uses seed 7 and an initial price of 50,000 USDT. The 5,000 synthetic bars run from January 1, 2025 at 00:01 UTC to January 4 at 11:20 UTC.

```bash
d=examples/community/rafalw3bcraft-driftcheck
out=artifacts/driftcheck
dotnet build -c Release -m:1
dotnet test "$d/tests" -c Release -m:1
dotnet run --project examples/Bytex.Examples -c Release --no-build -- write-sample-catalog "$out/catalog" 5000
run_check() {
  dotnet run --project src/Bytex.Cli -c Release --no-build -- \
    --plugins "$d/bin/Release/net10.0" backtest --config "$1" --output "$2"
}
run_check "$d/backtest.json" "$out/reports"
sed 's/"concentrationCap": 0.25/"concentrationCap": 1.0/' "$d/backtest.json" > "$out/control.json"
run_check "$out/control.json" "$out/control"
```

Compare `$out/reports/driftcheck/result.json` with the included `result.json`. Two runs matched in every field except runStarted, runFinished and elapsedSeconds. There were 61 closed positions, no open positions, 122 fills and 9,958.992866 USDT remaining. The tests are outside the solution and need the explicit test command above.

## What the cap changed

| Series | Cap | Fills | P&L before fees (USDT) | Fees (USDT) | Net P&L (USDT) | Max drawdown |
|---|---:|---:|---:|---:|---:|---:|
| Synthetic | 100% | 124 | +23.11 | 66.33 | −43.22 | 0.435% |
| Synthetic | 25% | 122 | +24.33 | 65.34 | −41.01 | 0.413% |
| November 2026 | 100% | 774 | −31.65 | 513.93 | −545.58 | 5.547% |
| November 2026 | 25% | 246 | −49.18 | 163.46 | −212.65 | 2.126% |

In the historical replay the filter saved 350.47 USDT in fees, while gross P&L deteriorated by 17.54 USDT. Lower turnover explains the smaller loss. Neither series demonstrates a profitable strategy. Figures are rounded independently.

## Optional historical replay

Use the same SIM instrument and [Binance public spot archive](https://github.com/binance/binance-public-data) for November 2026 UTC. The archive contains 43,200 minute candles. Column 6 is each bar’s close time in microseconds. The archive is not redistributed. Continue in the same shell with a fresh historical catalog.

```bash
file=BTCUSDT-1m-2026-11.zip
curl -fSL "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/$file" -o "$out/$file"
echo "3df0dc85c91e2bbfa94ffeeb2ad8892361cd53321858765585f4dac472cf20ab  $out/$file" | sha256sum -c - || exit 1
unzip -p "$out/$file" > "$out/nov.csv"
dotnet run --project examples/Bytex.Examples -c Release --no-build -- write-sample-catalog "$out/nov" 0
dotnet run --project src/Bytex.Cli -c Release --no-build -- catalog import-csv \
  --path "$out/nov" --file "$out/nov.csv" --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider --timestamp-format unix_us \
  --no-header --columns timestamp=6,open=1,high=2,low=3,close=4,volume=5
for variant in "$d/backtest.json" "$out/control.json"; do
  name=$(basename "$variant" .json)
  sed 's|driftcheck/catalog|driftcheck/nov|' "$variant" > "$out/nov-$name.json"
  run_check "$out/nov-$name.json" "$out/nov-$name"
done
```
