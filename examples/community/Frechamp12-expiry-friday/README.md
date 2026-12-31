# Expiry Friday

**Hold the coin while its trend is up, but be in cash for the 48 hours before each monthly options expiry.**

On the last Friday of every month at 08:00 UTC, [Deribit's monthly options expire](https://support.deribit.com/hc/en-us/articles/25944688876957-Contract-Introduction-Policy).
The date is known years ahead, so a strategy can plan around it without downloading anything. This one asks a single
question: is it worth stepping aside first?

**Result:** over 95 months, stepping aside turned 10,000 USDT into 352,715 instead of 256,233 on BTC. It passed all four
marks [written down before the first engine run](PROTOCOL.md), including on five coins not looked at before.
**Most of that came before 2023.** Since then the gain is 3.8 % in total on BTC, and two of the five coins did worse with
the rule than without it. Treat it as an effect that was there and has mostly faded, not as money to be made.

![Advantage over the plain rule for the real expiry window and 27 decoys](evidence/decoys.svg)

*Orange is the real window. Grey is the same 48 hours moved 1 to 27 days earlier.*

## Rules

| | |
| --- | --- |
| Market | `BTC/USDT` spot, long only, cash account, no leverage |
| Candles | 1 hour |
| Trend | Up while the last daily close (00:00 UTC) is above the average of the last 100 daily closes |
| Window | From 48 hours before 08:00 UTC on the last Friday of the month, until that moment |
| Buy | Trend up and outside the window, with 95 % of the cash |
| Sell | Trend no longer up, or the window opens: everything |
| Risk | No leverage and no shorts; the trend rule is the only stop. The worst fall was 41 %, much the same as without the calendar (40 %) |
| Fills | Decided at an hourly close, filled at the next candle's open, 0.1 % fee each. No slippage is added |

The calendar is computed in [ExpiryCalendar.cs](strategy/ExpiryCalendar.cs) from the date alone.

## Figures to check

From [result.json](result.json), the unedited engine output of [backtest.json](backtest.json), Engine 1.0.1, commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`:

| Figure | Value |
| --- | ---: |
| Starting balance | 10,000 USDT |
| Ending balance | 352,715.30602565 USDT |
| Fills | 204 |
| Fees | 33,092.65894285 USDT |
| Maximum drawdown | 41.32 % (114,688.54 USDT) |
| Winning positions | 43 of 102 |

[tool/crosscheck.py](tool/crosscheck.py) works the same rule out in Python without the engine and reaches the same
ending balance to the eighth decimal.

## Is it the expiry, or just any 48 hours?

Staying out of a market for two days can help by luck, so the same window was tried on every other day of the cycle.

| | Plain | Expiry | Advantage a year | Rank among 28 windows |
| --- | ---: | ---: | ---: | ---: |
| BTC | 256,233 | 352,715 | +4.0 % | 1 |
| ETH | 101,726 | 178,051 | +7.1 % | 1 |
| BNB | 610,843 | 640,037 | +0.6 % | 6 |
| XRP | 3,194 | 10,759 | +15.3 % | 2 |
| LTC | 9,849 | 19,761 | +8.8 % | 2 |
| ADA | 398,761 | 597,301 | +5.1 % | 1 |
| TRX | 24,943 | 40,939 | +6.3 % | 4 |

| Mark set beforehand | Outcome |
| --- | --- |
| BTC beats plain in 2019-2022 and in 2023-2026 | Pass: +32.6 % and +3.8 % |
| BTC's real window is in the top 3 of 28 | Pass: 1st |
| Beats plain on at least 4 of the 5 unseen coins | Pass: 5 of 5 |
| Mean advantage on the unseen coins is in the top 3 of 28 | Pass: 2nd, behind the window one day earlier |

The best decoy for the unseen coins ends one day before the expiry and shares half of its hours. All 28 windows are in
[evidence/tables.md](evidence/tables.md).

## Why not to trust it too far

- **It has faded.** This check was added after the results were known. Gain from the calendar on the unseen coins:

  | | BNB | XRP | LTC | ADA | TRX |
  | --- | ---: | ---: | ---: | ---: | ---: |
  | 2019-2022 | +16.5 % | +155.4 % | +116.0 % | +51.7 % | +91.1 % |
  | 2023-2026 | -1.5 % | +31.9 % | +1.5 % | +7.9 % | -14.1 % |

- **BTC and ETH were not unseen.** The idea came from looking at their prices, and it is the survivor of three.
- **The coins move together.** Five coins passing is much less than five separate confirmations.
- **All seven coins are survivors** that are still large today. Coins that died are not here.
- **Costs decide it.** The calendar adds 104 fills on BTC. About 0.3 % of extra cost on each would erase its whole advantage.
- **Size matters.** An order may take 10 % of an hour's volume. The BNB and ADA accounts grew large enough to hit that limit
  in some runs, so their figures include purchases that were cut short. BTC never hit it.
- Nothing here shows *why* prices were weaker before an expiry. This is research, not advice.

On BTC the rule also beat plain with a trend of 50 or 200 days, and with a window of 24 or 72 hours ([tables](evidence/tables.md)).

One thing changed after the protocol was written, before any trade had been simulated: orders are market-to-limit instead of
market, because the engine does not accept a plain market order for the next open.

## Reproduce

From the repository root, with the .NET 10 SDK and Python 3.10 or later. Prices are Binance's
[public archive](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/1h/), September 2018 to November 2026.
Every file is checked against its published SHA-256. The first four months only fill the trend average.

```sh
E=examples/community/Frechamp12-expiry-friday
dotnet build src/Bytex.Cli -c Release
dotnet build $E/strategy -c Release
python3 $E/tool/study.py data
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll --plugins $E/strategy/bin/Release/net10.0 backtest --config $E/backtest.json --output ./reports
python3 $E/tool/crosscheck.py
```

The data step should print `72243 hourly candles, 99 archives, digest 0e388d25df23f68c2d53a4bd95e75c7516cf33eb007ab7c70509622a3dde034a`.
A second run gives the same `result.json` except for `runStarted`, `runFinished` and `elapsedSeconds`.

The tests, and the whole study (237 backtests, about seven minutes on four cores):

```sh
dotnet test $E/tests
python3 $E/tool/study.py data --all
rm $E/evidence/runs.csv
python3 $E/tool/study.py runs
python3 $E/tool/study.py report
```

If `data.binance.vision` is blocked where you are, add
`--base https://s3-ap-northeast-1.amazonaws.com/data.binance.vision` to the data step. It is the same archive.

Built with the help of an AI assistant (Claude).
