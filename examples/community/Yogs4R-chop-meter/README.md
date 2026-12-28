# Fuenzer Chop Meter

Is a breakout more worth buying after the market has recently failed at several breakouts? On BTC/USDT, the meter met the fixed rule and reduced the loss, but the strategy still lost 2.89% after costs in the final test (2024 to November 2026). Without the meter, the same breakouts lost 26.55%.

Market: Binance spot BTC/USDT, 1-hour candles, long only. Format: strategy document (JSON), no C#.

## Related work

- **#5607 is the closest idea.** It trades the same market and timeframe, and enters after three losing shadow trades in a row. This entry counts failed signals from price, inside a 120-candle window, and they do not need to be consecutive.
- **#3395** pauses for 72 candles after three losses in a row, or after a drawdown. That is the opposite direction: losses close the gate there, and failures open it here.
- **#2487** counts breakout closes since the last swing low and buys the second or a later one. This entry counts only the breakouts that failed.
- **#2594** uses a failed breakout to exit its own trade. Here, earlier failures decide whether to enter.

To measure the difference from #5607, `verify_meter.py` includes a simple "last three trades lost" gate on the same breakouts. It is my own simplified version, not the code of #5607. The two gates have a **partial overlap**. In the final test that gate was open on 39.3% of all breakouts and on 49.6% of the breakouts the meter allowed (development: 34.6% and 44.9%). It returned -9.90% in the final test and +2.66% in development.

## Rules

| Part | Rule |
|---|---|
| Breakout | The close crosses above the highest high of the previous 20 candles |
| Failure | Within 12 candles, the close crosses below the middle of the 20-candle range. Counted once per breakout |
| Meter | Failures in the last 120 candles. Counted with or without an open position |
| Entry | A new breakout while the meter is at least 2 and there is no open position. Market order |
| Exit | The close crosses below the middle of the range, or the stop is hit |
| Stop | Lowest low of the previous 20 candles, minus 0.5 ATR(14). It does not move |
| Size | 0.5% of the free balance at risk down to the range low, and at most 50% of that balance |

The stop sits 0.5 ATR below the price used for sizing, so a stopped trade can lose more than 0.5%. See Limitations.

**How the meter works in JSON.** `cond.once` passes one failure per breakout and `flow.counter` keeps a running total. `ind.slope` over 120 candles, multiplied by 120, gives the failures inside the window. Dividing and multiplying again can turn 2 into 1.999..., so the threshold is "above 1.5" instead of "at least 2".

## Decision rule, fixed before the final test

The meter is supported only if, in the final Engine run, it beats the no-gate version on both total return and mean net return per trade, and at most 5% of 1,000 random gates (seed 1, engine fills) match or beat it on return. Otherwise the result is reported as not supported.

How each part is measured:

- **Final Engine run:** `backtest.json` in this directory, 2023-12-26 to 2026-12-01 UTC. The first days only warm up the meter.
- **No-gate version:** the same run with the parameter override `minFails` = -1.
- **Total return:** `returnPercent` for USDT in `result.json`.
- **Mean net return per trade:** the average of `RealizedReturn` in `positions.csv`, which is after fees.
- **Random gates:** `verify_meter.py --study --fills engine --runs 1000 --seed 1`, the line "at least as good as the meter on return".

This rule was committed in `959e760`, before any data from 2024 onward was downloaded. All three conditions were met: -2.89% against -26.55%, -0.201% against -0.395% per trade, and 1.2% of random gates.

## Results

100,000 USDT start, 0.1% fee per fill. "Mean" is the net return per trade. "Window/limit" is the meter window and the failure limit, in candles.

**Final test**, 2023-12-26 to 2026-12-01, run with the rules locked:

| Version | Trades | Return | Max drawdown | Mean |
|---|---:|---:|---:|---:|
| **Meter, 120/12 (submitted)** | **219** | **-2.89%** | **12.40%** | **-0.201%** |
| No gate | 454 | -26.55% | 31.20% | -0.395% |
| Meter reversed (fewer than 2 failures) | 255 | -25.23% | 26.99% | -0.564% |
| Window/limit 96/8 | 82 | -1.62% | 6.80% | -0.271% |
| Window/limit 96/12 | 148 | +2.54% | 9.17% | -0.111% |
| Window/limit 96/18 | 213 | -4.02% | 11.93% | -0.249% |
| Window/limit 120/8 | 132 | -4.22% | 8.03% | -0.276% |
| Window/limit 120/18 | 291 | -13.74% | 18.49% | -0.329% |
| Window/limit 168/8 | 212 | -12.54% | 14.41% | -0.367% |
| Window/limit 168/12 | 316 | -14.84% | 19.86% | -0.326% |
| Window/limit 168/18 | 377 | -20.17% | 24.77% | -0.352% |

The 96/12 setting made money in the final test, but it was not chosen: 120/12 was locked beforehand, and switching now would be picking a winner after the fact. By year, the submitted version returned +2.68% in 2024, -8.54% in 2025 and +3.71% in 2026 to November.

**Development**, 2019-12-26 to 2024-01-01:

| Version | Trades | Return | Max drawdown | Mean |
|---|---:|---:|---:|---:|
| **Meter, 120/12 (submitted)** | **217** | **+3.96%** | **7.97%** | **+0.076%** |
| No gate | 568 | -19.74% | 28.14% | -0.249% |
| Meter reversed (fewer than 2 failures) | 374 | -21.71% | 26.29% | -0.393% |
| Window/limit 96/8 | 82 | +2.15% | 6.27% | +0.105% |
| Window/limit 96/12 | 143 | +4.80% | 5.67% | +0.198% |
| Window/limit 96/18 | 228 | +2.86% | 10.22% | +0.045% |
| Window/limit 120/8 | 134 | +6.05% | 5.76% | +0.199% |
| Window/limit 120/18 | 325 | +1.69% | 10.15% | -0.021% |
| Window/limit 168/8 | 204 | +0.56% | 10.15% | -0.010% |
| Window/limit 168/12 | 331 | -3.22% | 10.51% | -0.125% |
| Window/limit 168/18 | 440 | -8.27% | 14.44% | -0.147% |

**Random gates.** The meter's open and closed periods are shifted along the calendar 1,000 times. The table shows how many shifts match or beat the real meter:

| Period | Fills | On total return | On mean per trade |
|---|---|---:|---:|
| Final test | Engine | 1.2% | 2.2% |
| Final test | Close | 1.3% | 2.4% |
| Development | Engine | 2.3% | 2.3% |
| Development | Close | 3.6% | 3.3% |

A separate check on Bitstamp data from 2019-10 through 2023, done after the development run and before the final test, and not included here, gave 5.5% on total return and 9.7% on mean per trade. The development-period evidence is weaker there.

## Data, fees and fills

- **Source:** monthly 1-hour files from `data.binance.vision`. `prepare_data.py` checks each zip against Binance's checksum and `checksums.txt`, and stamps each candle at its close. No market data is included here. Binance publishes it under CC BY-NC-SA 4.0, with its own additional terms.
- **Fees:** 0.1% maker and taker, from `btcusdt.instrument`.
- **Fills:** a market order fills halfway between the close and the candle's worst price (high for a buy, low for a sell). One order may take at most 10% of a candle's volume; no order reached that limit.
- **Python check:** `verify_meter.py` recounts every entry signal without the Engine. All 407 final and 405 development signals match. Its random gates and three-loss gate use a simplified trade model, so its drawdowns differ from the Engine's.

## Reproduce

Needs the .NET 10 SDK, Python 3.9 or later and bash. Tested on Engine 1.0.1, commit `0cc833d`. Run from the repository root. `data/` is ignored by git. Start with an empty `data/chop-meter`, because importing twice can duplicate candles.

```bash
S=examples/community/Yogs4R-chop-meter
D=data/chop-meter
SERIES=bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider
dotnet build
bytex() { dotnet run --no-build --project src/Bytex.Cli -- "$@"; }

python3 $S/prepare_data.py 2023-12 2026-11 --dir $D/zips --out $D/final.csv
bytex catalog add-instrument --path $D/catalog --file $S/btcusdt.instrument
bytex catalog import-csv --path $D/catalog --file $D/final.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series $SERIES --timestamp-format unix_ms
bytex documents validate --document $S/strategy.json --catalog $D/catalog
bytex backtest --config $S/backtest.json --output $D/reports --document-diagnostics
python3 $S/verify_meter.py $D/final.csv --start 2023-12-26 --end 2026-12-01 \
  --decisions $D/reports/chop-meter-final/decisions.jsonl --study --fills engine
```

Expected: 219 positions, final balance 97,105.88856063 USDT, maximum drawdown 12.40%, and 407 matching signals. Run ids and timings aside, `result.json` should be identical.

For the no-gate version, override one parameter. The other settings work the same way with `window` and `failBars`. The reversed meter needs a copy of `strategy.json` with `gt` changed to `lt` in the node `enough`.

```bash
sed -e 's/chop-meter-final/chop-meter-no-gate/' \
  -e 's/"strategyId"/"parameterOverrides": { "minFails": -1 }, "strategyId"/' $S/backtest.json > $D/no-gate.json
bytex backtest --config $D/no-gate.json --output $D/reports
```

For development, prepare 2019-12 to 2023-12 into a second catalog, and use `start` 2019-12-26 and `end` 2024-01-01.

## Limitations

- **It loses money.** 2025 alone lost 8.54%. The meter made a losing breakout rule lose less.
- **A few trades carry the result.** Without its three best trades, the final test would have lost about 14,833 USDT instead of 2,894. Development would have lost about 4,234 USDT instead of gaining 3,959.
- **One trade is from before 2024.** It opened on 2023-12-31 at 10:00 UTC, lost 300.75 USDT and is included.
- **Real risk can pass 0.5%.** The largest loss was 0.67% of the balance in development and 0.66% in the final test.
- **Fill price matters.** With fills at the close, the Python model shows +7.42% for the final test instead of -2.89%.
- **Missing data.** Binance has no candle for 31 hours in the development period. They are reported, not filled. The final test has no gaps.
- **The final test is not fully blind.** I already knew that #5607 lost money in 2024-2026.
- **The direction was reversed during research.** The original idea was to stand aside after failed breakouts. Bitstamp data from 2020 to 2023 pointed the other way, so the rule was reversed, then checked on 2015-2019. The threshold of 2 was also picked after seeing those results.
- **Many variations were tried in early research,** on Bitstamp data from 2015 to 2023: 2 signal types, 2 timeframes, 3 thresholds, 15 setting combinations, 3 range lengths, and a two-way meter that did worse on 1-hour candles. This makes the development results look better than they should.

AI use: Claude helped with the idea, the research, the scripts, the runs and this README. I chose this idea from several candidates, required it to differ from #5607, and approved the locked rules before the final test. This is research, not investment advice.
