# SOL resilience versus BTC

This document reads Binance spot BTC/USDT and trades only Binance spot SOL/USDT, long only, on 1-hour candles. The idea is that SOL is worth buying after a sharp BTC decline when SOL has fallen much less than a fixed relationship to BTC would predict, and only after BTC has stopped falling and SOL closes above its recent high.

`strategy.json` is the submitted strategy. `result.json` is the Engine result for `backtest.json`. The other result files are the out-of-sample run and the comparison that drops every BTC condition.

## Rules

All figures below are the values frozen in `strategy.json` before any backtest.

- Past day: 24 hourly bars. Rate of change is the Engine `ind.roc` percent, close versus the close 24 bars earlier.
- BTC fell sharply: BTC 24-bar ROC is below -3%.
- Usual relationship: expected SOL ROC = 1.5 × BTC ROC. The catalog has no beta estimator, so 1.5 is a fixed parameter.
- SOL held up: SOL ROC minus that expected ROC is greater than 2 percentage points.
- Setup: both of those conditions are true on the same hourly close. A latch stays armed until the residual is less than or equal to 0.
- BTC stabilized: BTC 6-bar ROC is at least 0.
- SOL entry: SOL close crosses above the highest high of the previous 12 bars, the current bar excluded. The buy also requires the latch, the BTC stabilize condition, a flat SOL position, and the daily loss halt still open.
- Exit: close the SOL position when the residual is less than or equal to 0. Separately, a protective stop sits 2 × ATR(14) below the entry, and a time stop closes the position after 48 hourly bars. There is no profit target and no trail.
- Size: 0.5% of the account at risk to the stop used for sizing, and at most 25% of the balance in the position. The sizing stop is the signal close minus 2 × ATR(14). The protective stop is anchored to the fill.
- Daily halt: after two losing SOL closes in the same session day, no new entry until the next session. The catalog has no loss-count node. `risk.cooldown` with `bars` 24 and `afterAnyClose` false is used only as a detector: `barsLeft` equals 24 on the evaluation that sees a fresh losing close. A counter increments on that pulse and resets on `level.session` `sessionStart` with boundary `00:00`. Close-stamped hourly bars are shifted back by 1 nanosecond for session grouping, so the counter resets on the 01:00 UTC close. `cooldown.ok` is not an entry gate.

Orders are market orders on SOL only. BTC never receives an order.

## Adaptations required by the JSON catalog

- Beta is the constant 1.5. The catalog can multiply and subtract series. It cannot estimate a rolling beta.
- The two-loss halt is the cooldown-detector plus counter described above. `risk.dailyLoss` limits a loss amount, not a count of losing trades.
- `risk.exit` enables a trail by default. This document sets `"trail": { "enabled": false }`.
- A document is evaluated on its first candle series. SOL is the first instrument and the first candle series. On a node that reads both markets, the SOL edge is listed before the BTC edge, because a node's market comes from the first connected input that has a bar source.
- The backtest `data` list loads the BTC hourly series before the SOL hourly series, so the BTC candle with the same close time is already present when SOL is evaluated.
- The ordinary `backtest` command does not replay history from before the run start. Indicators warm on the opening bars of each window. The data windows start earlier than the run windows, and bars before the start are loaded and then skipped for dispatch.

## Data

Source: Binance public spot monthly archives at `https://data.binance.vision/data/spot/monthly/klines/{SOLUSDT,BTCUSDT}/1h/`, months 2022-12 through 2026-11. Each archive was checked against its `.CHECKSUM` file. `fetch_data.py` uses only the Python standard library, keeps the archive price strings, and writes close timestamps: archive open time plus one hour, in Unix milliseconds. Archives from January 2025 store open time in microseconds; the script converts those to milliseconds before adding the hour.

| File | SHA-256 |
| --- | --- |
| `SOLUSDT-1h.csv` | `e62566efc33220f2eb7a6b01457c964f11bc0d3bf2cca90ea4e7e7f6c220b0a2` |
| `BTCUSDT-1h.csv` | `479aa445927f01a369e3198f68a00344404f66b366a0467cc61a2b720ff87a5e` |
| `solusdt-instrument.json` | `e63bd4c8a6623a2a9788769cdff420c774d8f5d7a3922b98fa697b8250abc134` |
| `btcusdt-instrument.json` | `7e6f131e9312266520fda3615ee7c591a2d7d7669df49801cecbf10dcb53f751` |

Each CSV has 35,063 bars. The first close is 2022-12-01T01:00:00Z and the last close is 2026-12-01T00:00:00Z. Both symbols are missing the close at 2023-03-24T14:00:00Z. That bar was left missing.

The instrument files are the definitions fetched for this run and then pinned. A fresh `fetch-instruments` writes a new `eventTime`. Use the pinned files so the catalog matches this submission.

`data-checksums.txt` lists the SHA-256 of every monthly zip and of both CSVs.

## Windows, fees, and fills

Engine 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

| Run | Config | Window |
| --- | --- | --- |
| In sample, submitted | `backtest.json` | 2023-01-01T00:00:00Z through 2026-01-01T00:00:00Z |
| Out of sample | `backtest-oos.json` | 2026-01-01T01:00:00Z through 2026-12-01T00:00:00Z |
| Ablation, in sample | `backtest-ablation.json` | same as in sample |
| Ablation, out of sample | `backtest-ablation-oos.json` | same as out of sample |

The 2026-01-01T00:00:00Z close stays in the in-sample window only. Parameters were not changed after either window was run. The out-of-sample window was run only after the in-sample run.

Every run starts with 100,000 USDT on a Binance cash account. The fee model is 0.1% of fill notional. `probSlippage` is 1, so a market order can slip one tick, and `fillModelSeed` is 42. Bar execution is `ohlcPath`.

The ablation uses the same SOL breakout, stop, time stop, sizing, and two-loss halt. It removes the BTC decline, the residual resilience test, the BTC stabilize wait, and the relative-strength exit, because each of those needs BTC. It is the comparison for whether the BTC conditions help.

## Results

Currency is USDT. Equity is the mark-to-market USDT equity at the end of the window. Drawdown is the Engine maximum drawdown on that equity. Win rate counts closed positions only.

| Run | Ending equity | Total P&L | Return | Max drawdown | Positions | Win rate | Fees |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Resilience, in sample | 100,677.61430828 | 677.61430828 | 0.68% | 4,001.47580571 (3.89%) | 30 closed, 0 open | 43.3% (13 won, 17 lost) | 880.54765172 |
| Resilience, out of sample | 100,566.6256959 | 566.6256959 | 0.57% | 952.3308873 (0.95%) | 8 closed, 1 open | 25.0% (2 won, 6 lost) | 331.6197741 |
| Ablation, in sample | 138,608.72507293 | 38,608.72507293 | 38.61% | 15,017.28676686 (9.99%) | 477 closed, 0 open | 32.7% (156 won, 321 lost) | 24,532.13353707 |
| Ablation, out of sample | 98,219.04790297 | -1,780.95209703 | -1.78% | 10,536.70956088 (9.81%) | 147 closed, 1 open | 30.6% (45 won, 102 lost) | 7,007.46396703 |

On the out-of-sample runs a SOL position was still open at 2026-12-01T00:00:00Z. The summary line's USDT `end` balance is cash after that purchase. Ending equity above includes the open SOL marked at the last close. For the resilience out-of-sample run, cash USDT was 76,544.4317259, realized P&L was 374.6335159, and unrealized P&L was 191.99218.

In sample, the BTC conditions produced 30 trades and a small gain, with a smaller drawdown than the SOL breakout alone. The same SOL entry without those BTC conditions produced 477 trades and a larger gain, with a larger drawdown and much larger fees. Out of sample, the resilience run finished slightly positive and the ablation finished slightly negative. Thirty in-sample trades is a small sample. These runs do not show that the BTC comparison improves the SOL breakout's return.

A rerun of each of the four configurations reproduced `result.json` apart from `runStarted`, `runFinished`, and `elapsedSeconds`.

### One trade to check by hand

The first in-sample position opened on the SOL close at 2023-03-10T14:00:00Z. On that bar SOL closed at 17.58, the previous close was 16.96, and the highest high of the prior 12 bars was 17.33, so the close crossed above that high. BTC 24-bar ROC was -6.99805010744682%, SOL 24-bar ROC was -5.382131324004306%, and the residual versus 1.5 × BTC ROC was 5.114943837165925 percentage points. BTC 6-bar ROC was 1.159390946386563%. The buy filled 573.509 SOL at 17.59. The position closed at 2023-03-11T14:00:00Z. On that close the residual was -0.7998746378244995, SOL closed at 17.30, and the sell filled at 17.29, for a realized loss of 192.05669392 USDT. `positions.csv` from the run records that exit as `close`.

## Reproduce

From the BYTEX repository root, with .NET 10 and this directory copied to `examples/community/gchacon011-sol-btc-resilience/`:

```sh
python3 examples/community/gchacon011-sol-btc-resilience/fetch_data.py ./data

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/gchacon011-sol-btc-resilience/solusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/gchacon011-sol-btc-resilience/btcusdt-instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./data/csv/SOLUSDT-1h.csv --kind bars --instrument bx-market:v2/BINANCE/SOLUSDT --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./data/csv/BTCUSDT-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gchacon011-sol-btc-resilience/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gchacon011-sol-btc-resilience/strategy.json --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gchacon011-sol-btc-resilience/backtest.json --output ./reports
```

The submitted figures are in `reports/sol-btc-resilience-is/result.json`. The other configs write `sol-btc-resilience-oos`, `sol-btc-resilience-ablation-is`, and `sol-btc-resilience-ablation-oos`.

Both documents validated with 0 warnings, with and without `--catalog`.

## Nearby upstream pull requests

These are similar ideas already proposed upstream. This document does not reuse their rules.

- [#370](https://github.com/BYTEX-TRADE/bytex/pull/370) failed-breakdown reclaim on a range low.
- [#2603](https://github.com/BYTEX-TRADE/bytex/pull/2603) prior-day low reclaim on BTCUSDT.
- [#6054](https://github.com/BYTEX-TRADE/bytex/pull/6054) swing-low sweep and reclaim.
- [#465](https://github.com/BYTEX-TRADE/bytex/pull/465) BTC-gated ETH relative strength, a two-instrument JSON document. ETH is held while it gains on BTC and BTC is above its 50-day average.
- [#528](https://github.com/BYTEX-TRADE/bytex/pull/528) BTC/LINK relative-strength rotation in C#.
- [#3339](https://github.com/BYTEX-TRADE/bytex/pull/3339) AVAX/BTC multi-timeframe relative strength in C#, including a 24-hour AVAX minus BTC spread and a Donchian breakout.
- [#5606](https://github.com/BYTEX-TRADE/bytex/pull/5606) BTC residual momentum: a daily regression of each coin on BTC, then trade the residual.
- [#5372](https://github.com/BYTEX-TRADE/bytex/pull/5372) Kalman SOL/ETH relative-value pairs.
- [#3232](https://github.com/BYTEX-TRADE/bytex/pull/3232) Kalman-filter dynamic beta pairs.

A search of upstream pull requests for resilience returned no strategy with that name. The entries above are the closest relative-strength or residual ideas found.

## Resumen

Esta estrategia lee BTC/USDT y solo compra SOL/USDT al contado, en velas de 1 hora. Arma la entrada cuando BTC cae más de un 3% en 24 horas y SOL cae menos de lo que indicaría una beta fija de 1.5. Compra cuando el cambio de BTC en 6 horas ya no es negativo y SOL cierra por encima del máximo de las 12 horas anteriores. Sale si SOL pierde esa fuerza relativa, por un stop de 2 ATR o a las 48 horas. Arriesga 0.5% por operación, limita la posición al 25% y deja de abrir operaciones el resto del día tras dos pérdidas.

En 2023-2025 el patrimonio final fue 100,677.61 USDT (+0.68%), con 30 operaciones cerradas. La misma entrada de SOL sin las condiciones de BTC terminó en 138,608.73 USDT (+38.61%), con 477 operaciones y una caída máxima mayor. En 2026, fuera de muestra, la estrategia con BTC terminó en 100,566.63 USDT de patrimonio (+0.57%), con una posición todavía abierta. La comparación sin BTC terminó en 98,219.05 USDT (-1.78%). En esta muestra, la comparación con BTC redujo el número de operaciones y no mejoró el resultado dentro de muestra.
