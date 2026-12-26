# Shadow first

A long-only BTCUSDT breakout that paper trades every signal and buys for real only after the paper trades have lost three times in a row.

**Result: it lost money.** From January 2024 to November 2026 the account went from 100,000 to 81,755.90 USDT (-18.24%) after fees. I did not find good evidence that the shadow filter improves the signals it trades.

Written with AI assistance (Claude Code).

## The idea

Breakouts tend to fail in runs while a market is ranging. If that is true, the signal that follows several failures might be better than an average one. The strategy tests this by keeping a paper twin of the base strategy running and waiting for it to lose.

## Rules

Market: Binance spot `BTCUSDT`, 1 hour candles, decisions at the candle close. ATR is Wilder's, 14 bars.

| | |
|---|---|
| Entry signal | Close above the highest high of the previous 24 bars |
| Channel exit | Close below the lowest low of the previous 12 bars |
| Stop | Entry price minus 2 ATR, resting at the venue |
| Filter | Real entry only if the last 3 closed paper trades were losses |
| Size | 1% of the free USDT balance lost if the stop fills at its trigger, capped at 95% of the balance |
| Drawdown stop | No new entries once the account is 25% below its high (engine risk limit) |

The paper trade follows the same entry, exit and stop. There is at most one at a time. It assumes the fill prices the simulated venue uses, and charges 0.1% on each side. A net loss adds one to the count, anything else resets it to zero. A real trade opens and closes together with a paper trade. The count starts at zero at the beginning of each run.

`shadowLosses: 0` turns the filter off, which gives the base strategy used for comparison.

The parameters were fixed before the first run on market data and were not changed afterwards. `strategy/ShadowFirst.cs` holds the whole strategy.

## Fill and fee assumptions

- Fee 0.1% maker and taker, set on the instrument.
- A market order on a closed candle fills halfway between the close and the high (buy) or the low (sell). This is the engine's default and it is harsh.
- A stop fills at its trigger, or at the open if the bar gaps through it. Bar execution is `ohlcPath`.
- No random slippage and no seed.
- The instrument definition is written by hand in `prepare_data.py` (tick 0.01, lot 0.00001, minimum notional 5 USDT). I could not check it against the Binance API, which refused requests from my location.

## Data

Monthly 1h klines from <https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/>, January 2020 to November 2026, 83 files and 60,593 bars. `SHA256SUMS` lists the checksum of every file; its own SHA-256 is `5897a7114dc237baec51ae49ce5d85228a96f156b4de05c6c90bb23e902d9af7`. `prepare_data.py` downloads them, verifies them and stamps each bar with its close time.

31 hours are missing from the source, in 15 gaps between February 2020 and March 2023. They are left as gaps. The data is not redistributed here.

## Run it

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.116, Python 3. All commands run from the repository root. Downloads, the catalog, the built plugin and the reports go to `data/shadow-first/`, which the repository ignores.

```sh
dotnet build
dotnet build examples/community/QuyTu9868-shadow-first/strategy -c Release -o data/shadow-first/plugins/shadow-first
python3 examples/community/QuyTu9868-shadow-first/prepare_data.py
```

Build the catalog once. To redo it, delete `data/shadow-first/catalog` first.

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path data/shadow-first/catalog --file data/shadow-first/btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path data/shadow-first/catalog --file data/shadow-first/btcusdt-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
```

`backtest.json` is the submitted run. Its report is `result.json`.

```sh
dotnet run --project src/Bytex.Cli -- --plugins data/shadow-first/plugins backtest --config examples/community/QuyTu9868-shadow-first/backtest.json
```

`compare.json` holds the comparison runs, and `summarize.py` prints the figures below.

```sh
dotnet run --project src/Bytex.Cli -- --plugins data/shadow-first/plugins backtest --config examples/community/QuyTu9868-shadow-first/compare.json
python3 examples/community/QuyTu9868-shadow-first/summarize.py
```

Tests, with fill prices worked out by hand:

```sh
dotnet test examples/community/QuyTu9868-shadow-first/tests
```

## Figures to check in result.json

| Field | Value |
|---|---|
| `currencies[USDT].endingBalance` | 81755.90037715 USDT |
| `currencies[USDT].maxDrawdownPercent` | 24.97% |
| `currencies[USDT].totalCommissions` | 22130.27563835 USDT |
| `trades.closedPositions` | 143 (44 winners, 99 losers) |
| `fills` | 286 |

## Filter against no filter

January 2024 to November 2026, with the 25% drawdown stop. No parameter was tuned on any period.

| | Shadow first | Base |
|---|---|---|
| Return | -18.24% | -9.11% |
| Max drawdown | 24.97% | 25.08% |
| Closed trades | 143 | 96 |
| Profit factor | 0.77 | 0.86 |

The two columns do not cover the same time. The base hit the drawdown stop on 7 October 2024 and stopped buying; the filtered run stayed just under it until the end.

The runs below have the drawdown stop removed, so both sides cover the whole period. I added them after seeing the first results.

| Period | | Return | Max drawdown | Trades |
|---|---|---|---|---|
| 2024 to 2026 | Shadow first | -18.24% | 24.97% | 143 |
| 2024 to 2026 | Base | -52.10% | 60.51% | 371 |
| 2020 to 2023 | Shadow first | -0.78% | 31.33% | 185 |
| 2020 to 2023 | Base | -21.85% | 50.66% | 450 |

The smaller loss comes mostly from trading less. Per trade, the signals the filter took did a little better than the ones it skipped:

| Net % per trade | Taken | Skipped | t |
|---|---|---|---|
| 2024 to 2026 | -0.22 | -0.40 | 0.85 |
| 2020 to 2023 | -0.05 | -0.25 | 0.57 |

Neither difference is statistically significant, and both averages are negative.

Other values of N on 2020 to 2023, with the drawdown stop, show no pattern. They stop at different dates, so they are not strictly comparable.

| N | 1 | 2 | 3 | 4 | 5 |
|---|---|---|---|---|---|
| Return | -8.73% | +9.50% | +8.35% | -15.27% | -1.83% |

## Limits

- One market, one timeframe, one base strategy. It says little about the filter on a base strategy that has an edge of its own.
- The base strategy does not cover its costs here, so the filter had little to work with.
- The fill model is pessimistic. Results with quote or trade data could differ.
- Not tested in a sandbox or live. Paper state is not saved across restarts.
