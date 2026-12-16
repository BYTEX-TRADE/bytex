# A narrow range on unusually high volume

A busy four-hour candle covering little ground may indicate that opposing orders absorbed the flow. Bars alone cannot identify the aggressor. This strategy waits for a later close to pick a direction on the Bybit SOLUSDT linear perpetual.

## Signal

- Maintain six separate histories by UTC closing hour. Compare each bar with the previous 15 bars in its slot, so the 16:00 close competes only with earlier 16:00 closes. Compute separate medians of volume and high minus low before adding the current bar.
- Mark a range if volume reaches 1.5 times its positive median and the range is positive and no wider than its median. For example, median volume 100 and median range 6 qualify a bar with volume 150 and prices 98–102.
- A close above the marked high within two more bars buys, a close below the low sells. A wick or equality is insufficient. The original range has priority until confirmation or expiry. An unconfirmed second bar can mark a fresh range. A confirmation consumes the setup.
- Stop at the opposite edge and time out after 24 hours. In the example, a close at 103 buys with a stop of 98 and a target of 113.

## Execution and risk

Trade one position at a time. Size from 0.5% of the USDT balance divided by the distance from signal close to stop. Cap exposure at half the balance, round down to 0.1 SOL and enforce contract limits. Take profit at twice that distance from the signal close. Stops and targets are checked at closes only. Fees, gaps and delayed fills can push losses beyond the budget. Signals while busy are consumed. A missing interval resets the signal and requests a flat position. Flatten from 2025-12-31 20:00 UTC, leaving one bar for execution.

The configuration starts with 10,000 USDT at 1× leverage. Market orders use the OHLC path with 1% volume participation, 100 ms latency, one adverse tick and seed 42. The frozen contract assumes a 0.01 USDT tick, 5 USDT minimum notional and maker/taker fees of 2/5.5 basis points. Bars precede simultaneous funding settlements. The simulator uses the close as a funding mark proxy.

## 2025 replay

| Measure | Result |
| --- | ---: |
| Orders / fills | 28 / 28 |
| Closed / open positions | 14 / 0 |
| Winners / losers | 9 / 5 |
| Commissions (USDT) | 23.58780380 |
| Trading P&L after fees (USDT) | 243.10819620 |
| Net funding (USDT) | -4.28261077 |
| Final balance (USDT) | 10238.82558543 |
| Account return including funding | 2.3883% |
| Engine maximum drawdown excluding funding | 1.4009% |

Nine of fourteen breakouts won. Funding reduced the gain. With only fourteen observations the replay gives little evidence about how the rule behaves across regimes.

The flat balance reconciles as 10,000 plus trading P&L plus net funding. At this revision the engine's return and drawdown use the trading equity curve, which excludes funding. This single historical run does not establish a future edge.

## Reproduce

From the repository root at engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, use Bash, .NET 10, Python 3 and public Bybit access. The two file-based programs are excluded from the plugin build. `Check.cs` runs hand-calculated signal checks offline. `Fetch.cs` requires a new catalog directory. Reuse a verified catalog for subsequent runs. If Bybit returns rate limit error 10006, wait before retrying the fetch. The fetcher publishes only a complete catalog.

```bash
set -eu
ex=examples/community/astrorehan-slot-absorption
dotnet build src/Bytex.Cli -c Release --disable-build-servers
dotnet build "$ex" -c Release --disable-build-servers -warnaserror
dotnet run --file "$ex/Check.cs" -c Release --disable-build-servers
dotnet run --file "$ex/Fetch.cs" -c Release --disable-build-servers -- "$ex/obj/catalog"
cli=src/Bytex.Cli/bin/Release/net10.0/bytex
"$cli" catalog check --path "$ex/obj/catalog"
sha256sum "$ex"/obj/catalog/{bars,funding}/*/segments/*.parquet "$ex"/obj/catalog/instruments/*.json
for run in first second; do
  "$cli" --plugins "$ex/bin/Release/net10.0" backtest --config "$ex/backtest.json" --output "$ex/obj/$run"
done
python3 "$ex/verify.py"
```

The Bybit V5 linear SOLUSDT kline and funding history endpoints supply 2,190 four-hour closes and 1,095 eight-hour settlements after 2025-01-01 00:00 through 2026-01-01 00:00 UTC inclusive. The fetcher checks every timestamp. SHA-256 values in command order are

```text
e90fbebeb1e61cf90f00c963f48fc45d9f51b0e497defafed1d43aadbd988628  bars
9418ff759bff9b99d75104bcab7bbcca568e1e35470383996ddfba1e7d8bc48b  funding
6bf3387f6886aa944629105dca1dcfefb04948952de88ad1fe38a71cac3babd2  instrument
```

The verifier compares both runs with the submitted result, omitting only `runStarted`, `runFinished` and `elapsedSeconds`. It checks every entry time and side against an independent pass over the raw candles, then reconciles fills, fees, net funding and the ending balance.
