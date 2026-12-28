# Every version tried

All on Binance 4-hour candles, 1 January 2020 to 31 December 2023, with earlier candles used only to warm up the averages.
8 coins x 2 trend rules = 16 tests per row. Whole account in one coin. Fee 0.12% a side. Tax 31.2%. Full figures: `quick-test.csv`.

"Engine fills" is the engine's default: a buy on a candle fills halfway from the close to the high, a sell halfway to the low.
"One-tick fills" moves the price by one tick only.

## Trend against holding

| Version | Trend won before tax | Trend won after tax | Years with tax above profit |
| --- | --- | --- | --- |
| A. Engine fills, fees reduce the gain (main) | 1 of 16 | 0 of 16 | 39 of 80 |
| B. One-tick fills, fees reduce the gain | 6 of 16 | 1 of 16 | 33 of 80 |
| C. Engine fills, fees ignored in the gain | 1 of 16 | 0 of 16 | 37 of 80 |
| D. One-tick fills, fees ignored in the gain | 6 of 16 | 1 of 16 | 31 of 80 |

## The jar against the same trend rule without it, after tax

"Stops when tax is owed" needs money in the jar before it stops. "Literal" also stops after a losing start with an empty jar.

| Version | Smaller worst fall | More money | Less tax | Beat holding |
| --- | --- | --- | --- | --- |
| A, stops when tax is owed (main) | 15 of 16 | 9 of 16 | 16 of 16 | 0 of 16 |
| A, literal | 16 of 16 | 8 of 16 | 16 of 16 | 0 of 16 |
| B, stops when tax is owed | 16 of 16 | 8 of 16 | 16 of 16 | 1 of 16 |
| B, literal | 16 of 16 | 7 of 16 | 16 of 16 | 0 of 16 |
| C, stops when tax is owed | 15 of 16 | 9 of 16 | 16 of 16 | 0 of 16 |
| C, literal | 16 of 16 | 8 of 16 | 16 of 16 | 0 of 16 |
| D, stops when tax is owed | 16 of 16 | 8 of 16 | 16 of 16 | 1 of 16 |
| D, literal | 16 of 16 | 7 of 16 | 16 of 16 | 0 of 16 |

## Control test: does the tax pick better times to stop than chance?

Written on 27 December 2026, before the test was run.

**Pass mark: Tax Jar's worst fall is smaller than the middle random result in at least 12 of 16 tests.**

- Prices: 2020 to 2023 only. Main version A: engine fills, fees reduce the gain, whole account in one coin.
- Each random run uses the same trend rule, tax and jar. Only the pauses move. They keep Tax Jar's number and lengths, in 4-hour steps, never overlap, and are placed at random anywhere from 1 January 2020 to 1 January 2024. Pauses of no length are dropped.
- 200 random runs per test. Seed 20231231, plus the test's number from 0 to 15.
- "Worst fall" is the biggest drop from a peak in money after tax. "Middle" is the median: halfway between the 100th and 101st of 200. A tie is not smaller.
- Reported but not part of the pass mark: where Tax Jar ranks on final money after tax.
- Known weakness, noted in advance: a pause only stops buying. Tax Jar's pauses always begin just after a sale, but a random pause can begin while a coin is held, which leaves random runs in the market for longer. So two more things are reported, and neither changes pass or fail: time in the market, and a stricter version in which a random pause also sells the coin when it begins.

**Result: FAIL. 11 of 16, and 12 were needed.** Run on 27 December 2026. A second run gave an identical file.

| Coin | Trend rule | Tax Jar worst fall | Middle random | Tax Jar smaller? | Tax Jar final money | Middle random | Random runs Tax Jar beat on money |
| --- | --- | --- | --- | --- | --- | --- | --- |
| BTC | 4-hour | 57.1% | 49.6% | **No** | 0.64x | 1.77x | 0% |
| BTC | daily | 62.6% | 64.9% | Yes | 0.61x | 2.29x | 4% |
| ETH | 4-hour | 55.3% | 55.6% | Yes | 0.94x | 1.39x | 13% |
| ETH | daily | 70.1% | 76.3% | Yes | 3.94x | 3.01x | 80% |
| BNB | 4-hour | 63.9% | 68.9% | Yes | 0.93x | 2.01x | 40% |
| BNB | daily | 63.4% | 67.0% | Yes | 0.75x | 4.59x | 24% |
| XRP | 4-hour | 83.5% | 81.2% | **No** | 0.38x | 0.39x | 48% |
| XRP | daily | 75.8% | 78.2% | Yes | 0.62x | 0.48x | 65% |
| LTC | 4-hour | 77.1% | 85.0% | Yes | 0.44x | 0.34x | 73% |
| LTC | daily | 90.7% | 80.5% | **No** | 0.15x | 0.50x | 2% |
| ADA | 4-hour | 82.2% | 88.3% | Yes | 10.17x | 2.19x | 88% |
| ADA | daily | 82.5% | 83.4% | Yes | 8.60x | 7.65x | 72% |
| LINK | 4-hour | 76.9% | 78.0% | Yes | 1.81x | 1.14x | 73% |
| LINK | daily | 90.3% | 87.3% | **No** | 0.53x | 0.71x | 36% |
| TRX | 4-hour | 75.8% | 66.3% | **No** | 0.46x | 0.78x | 12% |
| TRX | daily | 60.3% | 68.5% | Yes | 0.95x | 1.40x | 27% |

- Final money: Tax Jar beat the middle random run in 6 of 16.
- Stricter version, where a random pause also sells: smaller worst fall in 9 of 16, more money in 7 of 16.
- Every run: `control-test.csv`.

No trading rule was added or tuned after this result.

## Position size and rehearsal

The size was then set to 25% of the account in each of BTC and ETH, for safety. No other size was compared with it. The 1% loss-per-trade idea in the original plan was dropped without being tried.

The final comparison was rehearsed once on 2020 to 2023 prices to check that it works. Nothing was changed because of it. Starting from 10,000 USDT:

| BTC and ETH account | Before tax | After tax | Worst fall after tax |
| --- | --- | --- | --- |
| Tax Jar | 10,625.63 | 9,154.19 | 31.85% |
| Trend without the jar | 36,114.91 | 19,087.95 | 38.57% |
| Holding | 63,364.15 | 46,714.54 | 76.33% |

On these older prices it passes marks 1 and 2 in `RULES.md` and fails marks 3 and 4: it falls more than 25%, and it loses money after tax.

## Final run, January 2024 to November 2026

Run on 28 December 2026, after [RULES.md](https://github.com/Gokuljawahar/bytex/blob/7267ef70c79067ead28ad81aeebe9594d56e045e/examples/community/gokuljawahar-tax-jar/RULES.md) was public at commit `7267ef70c79067ead28ad81aeebe9594d56e045e`. Marks 1, 3 and 5 passed. Marks 2 and 4 failed. Figures: `../final/`. Nothing was changed after it.

After the rules were locked, eight coin definition files were renamed from .json to .instrument, because Bytex's own tests try to run every .json file under examples. Their contents, the rules, the settings and the trading code did not change.
