# Who is selling: leveraged seller flush

**Result: the entry FAILS. Six of its seven pass marks are not met. It made only 26 trades, the average one lost 0.338 %,
and the account lost 1.63 %.** The strategy documents and the marks were published in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-leveraged-seller-flush)
before any price data was looked at for this rule. `strategy.json` and `control.json` have not changed since.

Market traded: `BTC/USDT` spot on Binance. Market read: the `BTCUSDT` perpetual, which is never traded. Candles: 1 hour.
JSON strategy document, no plugin needed.

A sharp fall can come from two kinds of seller. Owners sell coins they hold, usually on the spot market. Traders using
borrowed money are closed out on the perpetual futures market, whatever the price, which pushes the perpetual below spot
for a while. The strategy buys spot after a sharp fall only when that discount is unusually deep. The claim is that a fall
caused by forced sellers bounces more often.

## Rules

1. **Fall**: the 6-hour spot return is at least 2 standard deviations below its 720-hour average (`fallZ` -2).
2. **Discount**: perpetual close over spot close, minus 1, is at least 2.5 standard deviations below its 720-hour average
   (`discZ` -2.5).
3. Both must become true at an hourly close, with no position open.
4. **Entry**: a buy limit at that hour's spot close, cancelled one bar later if unfilled.
5. **Stop**: 3 ATR (24 hours) below the fill, resting at the venue.
6. **Exit**: after 24 hourly bars, at market. No target and no trail.

A stop-out should cost 0.5 % of the balance, no entry uses more than 50 % of it, and there are 24 bars of rest after any
closed trade. No new entry on a UTC day that has lost 1.5 %. No borrowing and no shorts. The account type is margin only
because the Engine refuses a perpetual instrument on a cash account.

## Results

10,000 USDT to start. "Average trade" is the net result after fees as a share of the entry value.

| BTCUSDT spot, February 2020 to November 2026, 0.1 % per fill | Trades | Average trade | Return | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| **Fall with a deep perpetual discount (submitted)** | 26 | **-0.338 %** | **-1.63 %** | 2.97 % |
| Control: the same fall, discount not unusual | 386 | -0.426 % | -28.78 % | 28.84 % |
| Weak filter (`discZ` -1) | 169 | -0.033 % | -7.15 % | 9.08 % |
| Submitted rule with a market entry | 26 | -2.161 % | -5.69 % | 5.98 % |

| Pass mark, written before any data was looked at | Found | Met |
| --- | --- | --- |
| 1. At least 40 closed trades, else "not enough evidence" | 26 | **no** |
| 2. Average net result per trade above zero | -0.338 % | **no** |
| 3. Beats the control by at least 0.30 points a trade | by 0.088 points (control -0.426 %) | **no** |
| 4. Beats the control in both halves (split at 30 June 2023) | -0.312 % against -0.526 %, then -0.388 % against -0.344 % | **no** |
| 5. Still above zero without the best 3 trades | -2.092 % | **no** |
| 6. Maximum drawdown no more than 10 % | 2.97 % | yes |
| 7. At least 6 of 8 neighbours beat the matching control | 4 of 8 | **no** |

Neighbours, each against the control with the same setting:

| Setting | Rule, average trade (trades) | Control | Rule beats control |
| --- | --- | --- | --- |
| `discZ` -2 | -0.305 % (54) | -0.407 % | yes |
| `discZ` -3 | +0.517 % (16) | -0.466 % | yes |
| `fallZ` -1.75 | -0.508 % (29) | -0.306 % | no |
| `fallZ` -2.25 | -0.205 % (23) | -0.223 % | yes |
| `holdBars` 12 | -0.631 % (26) | -0.512 % | no |
| `holdBars` 48 | -0.637 % (26) | -0.200 % | no |
| `atrMult` 2 | -0.761 % (26) | -0.472 % | no |
| `atrMult` 4 | +0.917 % (26) | -0.465 % | yes |

**What it shows.** The discount did not give a result that can be relied on. The two positive neighbours were not the
submitted setting and are not offered as a result.

**What it does not show.** The much smaller loss than the control is mostly from trading far less often. With 26 trades
the idea is not proved wrong either.

**Fills.** All 26 limit entries filled, none was left unfilled. With a market entry, which the Engine prices halfway from
the close to the candle's high, the average trade is -2.161 %. The limit assumption matters a great deal.

**A few trades carry the figures.** The best was +17.8 % (16 March 2020) and the worst -12.4 % (19 May 2021). Without the
best three the average is -2.092 %.

The full output is in `evidence/results/marks.txt`. Independent replay of the submitted run (`check`):

```text
bars 59850, fills 52, start equity 10000.00, replayed end equity 9837.38 USDT, average exposure 0.1 %
PASS equity curve: 59850 points compared, largest gap 0 USDT
PASS fills inside their candle: 52 of 52
PASS no borrowing: lowest cash 7713.85 USDT, lowest coin 0 BTC
```

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/sireadell-leveraged-seller-flush/strategy.json

# the data: Binance's public archive, each file checked against the SHA-256 published beside it. No account needed.
# Spot and perpetual files have the same names, so they need separate folders.
# Import into an empty folder. Importing the same market twice into one catalog stores its candles twice.
dotnet run --project examples/community/sireadell-leveraged-seller-flush/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --out ./data/leveraged-seller-flush/spot --catalog ./data/leveraged-seller-flush/catalog
dotnet run --project examples/community/sireadell-leveraged-seller-flush/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --market um --out ./data/leveraged-seller-flush/um --catalog ./data/leveraged-seller-flush/catalog

# the submitted run and its replay
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-leveraged-seller-flush/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-leveraged-seller-flush/tool -c Release -- check --result reports/sireadell-leveraged-seller-flush/result.json --catalog ./data/leveraged-seller-flush/catalog --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider

# neighbours, controls and market entry, then the marks
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-leveraged-seller-flush/evidence/neighbours.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-leveraged-seller-flush/evidence/controls.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-leveraged-seller-flush/evidence/market-entry.json
dotnet run --project examples/community/sireadell-leveraged-seller-flush/tool -c Release -- marks --reports ./data/leveraged-seller-flush/reports
```

Each side should give 83 files. Spot: 60,593 candles and 15 gaps (the missing hours are in
`evidence/results/spot-missing-hours.txt`), fingerprint `c5bcac650679e03d...`. Perpetual: 60,624 candles and no gaps,
fingerprint `ba7d97e56b2e0e3a...`. In the configurations the perpetual is listed before spot on purpose: bars with the same
time are played in the order they were added.

## Files

| Path | What it is |
| --- | --- |
| `strategy.json`, `control.json` | the strategy and its matched control |
| `backtest.json`, `result.json` | the submitted run and the Engine's result of it (without indentation, to save space) |
| `evidence/neighbours.json`, `controls.json` | the submitted setting, the weak filter and the eight neighbours, rule and control |
| `evidence/market-entry.json` | the submitted rule with a market entry |
| `evidence/results/` | the output of `marks` and `check`, and the missing spot hours |
| `tool/` | `binance` builds the catalog, `check` replays a result, `marks` judges the marks |

## Limits

- **One of nine.** Nine rules were frozen together in that commit before any market run, and all nine were then run. Three met their marks
  (`168-clocks`, `shuffle-test`, `rent-clock`) and six did not, this one among them.
- **Few trades.** Under four a year.
- Two hourly closes are not taken at exactly the same instant, so a small gap can be noise.
- No funding or borrowing cost is involved, because only spot is traded.
- Past prices do not promise future ones.

## Nearest entries

| Entry | What it does | How this differs |
| --- | --- | --- |
| #1638, #2701 | use funding, which settles every few hours | this uses the price gap at the close of the falling bar |
| #2136, #3763 | hedged trades that earn the gap | no hedge. The gap is only used to judge who is selling |
| #474, #2547 | buy washouts in one market | they see that price fell, not which market pushed it |
