# Tax Jar: an experiment that failed

**In 32 of 80 tax years tested, the trader lost money and still owed tax.**

**On new prices, January 2024 to November 2026, 10,000 USDT made 201.51 before tax and owed 1,195.86 in tax.**

"Lost money" means the year's finished trades came to a loss before tax, after trading fees. In India each winning crypto sale is taxed at 30% plus 4% cess, 31.2% in all, and losing sales do not reduce it. In 7 more of the 80 years there was a profit, but the tax was bigger. That makes 39.

> **Do not trade this.** The stopping rule failed its test. This is a research example, not tax or investment advice.

Tax Jar puts the tax from each winning sale in a jar, and stops buying when the jar is bigger than the year's profit. To see if that picks good times to stop, its pauses were moved to random dates, 200 times for each of 16 tests:

| Against the middle random run | Result | Needed |
| --- | --- | --- |
| Smaller worst fall | **11 of 16: failed** | 12, set before the run |
| More final money | 6 of 16 | reported only |

So its smaller falls may just come from trading less. It then had one final run on new prices, January 2024 to November 2026, and failed 2 of 5 pass marks: 10,000 USDT became 9,005.65 after tax.

What the 80 are:

- They are coin-and-rule tax years of the plain trend rule, without the jar: 8 coins x 2 trend rules x 5 Indian tax years. They are not 80 separate years.
- The coins move together, so these are far fewer than 80 independent results. 15 of the 32 cases come from the 2022-23 crash.
- The first and last tax years are partial: January to March 2020, and April to December 2023. They supply 2 and 5 of the 32.

| Tax year | Lost money and still owed tax | Tax bigger than profit, losses included |
| --- | --- | --- |
| 2019-20 (January to March 2020 only) | 2 of 16 | 3 of 16 |
| 2020-21 | 5 of 16 | 7 of 16 |
| 2021-22 | 5 of 16 | 7 of 16 |
| 2022-23 | 15 of 16 | 16 of 16 |
| 2023-24 (April to December 2023 only) | 5 of 16 | 6 of 16 |

## Before and after tax, 2020 to 2023

What each 1.00 became. The whole account is in one coin.

| Coin | Trend rule | Hold, before tax | Hold, after tax | Trend, before tax | Trend, after tax | Tax Jar, before tax | Tax Jar, after tax |
| --- | --- | --- | --- | --- | --- | --- | --- |
| BTC | 4-hour | 5.84x | 4.33x | 5.05x | 2.03x | 0.89x | 0.64x |
| BTC | daily | 5.84x | 4.33x | 4.91x | 1.44x | 0.87x | 0.61x |
| ETH | 4-hour | 17.51x | 12.36x | 8.75x | 2.53x | 1.64x | 0.94x |
| ETH | daily | 17.51x | 12.36x | 7.96x | 3.46x | 7.35x | 3.94x |
| BNB | 4-hour | 22.49x | 15.79x | 7.10x | 2.56x | 1.62x | 0.93x |
| BNB | daily | 22.49x | 15.79x | 8.23x | 3.56x | 1.20x | 0.75x |
| XRP | 4-hour | 3.15x | 2.48x | 0.21x | 0.03x | 0.64x | 0.38x |
| XRP | daily | 3.15x | 2.48x | 0.58x | 0.28x | 1.06x | 0.62x |
| LTC | 4-hour | 1.74x | 1.51x | 0.34x | 0.08x | 0.81x | 0.44x |
| LTC | daily | 1.74x | 1.51x | 0.58x | 0.32x | 0.28x | 0.15x |
| ADA | 4-hour | 17.78x | 12.54x | 6.87x | 1.03x | 19.75x | 10.17x |
| ADA | daily | 17.78x | 12.54x | 18.37x | 5.47x | 19.11x | 8.60x |
| LINK | 4-hour | 8.37x | 6.07x | 2.53x | 0.43x | 4.45x | 1.81x |
| LINK | daily | 8.37x | 6.07x | 0.94x | 0.36x | 1.50x | 0.53x |
| TRX | 4-hour | 8.05x | 5.85x | 0.38x | 0.09x | 0.70x | 0.46x |
| TRX | daily | 8.05x | 5.85x | 2.61x | 1.27x | 1.27x | 0.95x |

"Trend, before tax" is a run with no tax at all. "Tax Jar, before tax" is the Tax Jar run's account before its own tax bill is taken off.

## What failed

1. **The first claim.** This project set out to show trend trading beating holding before tax and losing after it. In the engine, trend beat holding in only 1 of 16 tests before tax, and 0 of 16 after. Trend mostly lost to holding before tax too, so tax is not why it loses. The first claim came from a browser test whose fills were too cheap.
2. **The control test.** Tax Jar stops buying when the tax owed is bigger than the year's profit. It fell less than the plain trend rule in 15 of 16 tests, but any strategy that trades less tends to. Against 200 runs with the same pauses at random dates, it had a smaller worst fall than the middle run in 11 of 16 tests. The pass mark, set before the run, was 12. On final money it beat the middle run in 6 of 16. These results do not show that tax picks better times to stop than chance.
3. **Earlier ideas.** Before this repository, three other fixes were tried in a browser test and dropped: a personal sell level, hedging with futures, and buying only in an uptrend.

Every version tried in the engine is in [trials/TRIALS.md](trials/TRIALS.md).

## Rules

1. Binance spot, long only, BTC and ETH, 4-hour candles.
2. Buy when a candle closes above its EMA(200). Sell when one closes below it.
3. After each winning sale, move 31.2% of the gain to the jar. The jar is never traded, and losses do not reduce it.
4. If the jar is above zero and bigger than the tax year's profit, stop buying until 1 April, India time. The jar is then paid out and starts again.
5. **Risk limit:** at most 25% of the account in each coin. This size was chosen for safety, not from results. There is no stop-loss.

The tax rate, the loss rule and the start of the tax year are settings. The jar is saved and restored after a restart.

The full rules, settings and pass marks were public before any price after 2023 was downloaded: [RULES.md](https://github.com/Gokuljawahar/bytex/blob/7267ef70c79067ead28ad81aeebe9594d56e045e/examples/community/gokuljawahar-tax-jar/RULES.md), commit `7267ef70c79067ead28ad81aeebe9594d56e045e`.

After the rules were locked, eight coin definition files were renamed from .json to .instrument, because Bytex's own tests try to run every .json file under examples. Their contents, the rules, the settings and the trading code did not change.

## Final run, January 2024 to November 2026

| Pass mark | Result | Figures |
| --- | --- | --- |
| 1. Smaller worst fall than the plain trend rule, on both coins | Passed | BTC 11.61% against 26.11%. ETH 19.09% against 21.50% |
| 2. Smaller worst fall than the middle random-pause run, on both coins | **Failed** | BTC 11.61% against 12.62%. ETH 19.09% against 15.95%, which is worse |
| 3. Worst fall under 25%, BTC and ETH account | Passed | 21.05% |
| 4. More money after tax than it started with, BTC and ETH account | **Failed** | 10,000 became 9,005.65 USDT |
| 5. Same result when run twice | Passed | only the clock times differ |

"Worst fall" is the biggest drop from a peak in money after tax. Mark 3 is easier to pass because at least half the account is cash when a coin is bought.

A rehearsal on 2020 to 2023 prices, before the rules were locked, had failed marks 3 and 4: a 31.85% worst fall, and 10,000 became 9,154.19 after tax. Nothing was changed because of it.

Each account starts with 10,000 USDT:

| Account | Version | Before tax | After tax | Worst fall after tax | Trades |
| --- | --- | --- | --- | --- | --- |
| BTC and ETH | Tax Jar | 10,201.51 | 9,005.65 | 21.05% | 91 |
| BTC and ETH | Trend, no jar | 11,777.65 | 8,585.47 | 37.25% | 202 |
| BTC and ETH | Hold | 10,239.08 | 9,943.11 | 43.25% | 2 |
| BTC alone | Tax Jar | 11,164.84 | 10,592.07 | 11.61% | 23 |
| BTC alone | Trend, no jar | 9,873.99 | 8,707.89 | 26.11% | 113 |
| BTC alone | Hold | 10,948.63 | 10,652.66 | 28.37% | 1 |
| BTC alone | Middle of 200 random-pause runs | 10,292.82 | 9,918.16 | 12.62% | - |
| ETH alone | Tax Jar | 10,719.15 | 9,741.07 | 19.09% | 51 |
| ETH alone | Trend, no jar | 12,211.47 | 10,105.46 | 21.50% | 89 |
| ETH alone | Hold | 9,289.41 | 9,289.41 | 28.09% | 1 |
| ETH alone | Middle of 200 random-pause runs | 11,027.12 | 10,053.95 | 15.95% | - |

For the trend rows, "before tax" is a run with no tax at all. For the others, it is the account before its own tax is taken off.

On BTC alone, Tax Jar did well: it ended above 177 of the 200 random runs. On ETH alone it ended above only 73. Two coins over one period cannot settle whether the BTC result was luck.

![Profit and tax owed by tax year for the Tax Jar account](profit-and-tax.svg)

In this run the tax was bigger than the profit in every tax year:

| Tax year | Profit before tax, USDT | Tax owed, USDT |
| --- | --- | --- |
| 2023-24 (January to March 2024 only) | -213.86 | 42.55 |
| 2024-25 | -566.97 | 113.41 |
| 2025-26 | 924.58 | 961.66 |
| 2026-27 (April to November 2026 only) | 57.75 | 78.24 |

To check `result.json`: 182 orders, 91 closed positions, 14 winners, and a USDT ending balance of 10,201.51054914. Its `maxDrawdownPercent` of 15.49 is before tax.

## Run it yourself

You need Git and the .NET 10 SDK. Run everything from the repository root. The engine commit is `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

Build and test:

```sh
dotnet build
dotnet build -c Release examples/community/gokuljawahar-tax-jar/lab
dotnet test examples/community/gokuljawahar-tax-jar/tests
```

Download the final run's candles. Each file is checked against Binance's checksum:

```sh
dotnet run -c Release --project examples/community/gokuljawahar-tax-jar/lab -- fetch BTC,ETH 2023-09 2026-11 ./tax-jar-data
```

It should print these two hashes:

```text
545ec64cd85c0337e8dfde65ed585b8ea64bf7fb50dd0a16fbf154e41256747b  BTCUSDT-4h.csv
faa373d20cd11b15ed3c3acf3481e0b0465142d10bf49953d0d132c1367b324c  ETHUSDT-4h.csv
```

Put them in a Bytex catalog:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./tax-jar-data/catalog --file examples/community/gokuljawahar-tax-jar/data/instruments/BTCUSDT.instrument
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./tax-jar-data/catalog --file examples/community/gokuljawahar-tax-jar/data/instruments/ETHUSDT.instrument
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./tax-jar-data/catalog --file ./tax-jar-data/BTCUSDT-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./tax-jar-data/catalog --file ./tax-jar-data/ETHUSDT-4h.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
```

Run the backtest. It writes `reports/tax-jar-2024-2026/result.json`:

```sh
dotnet run --project src/Bytex.Cli -- --log-level Warning --plugins examples/community/gokuljawahar-tax-jar/src/bin/Release/net10.0 backtest --config examples/community/gokuljawahar-tax-jar/backtest.json --output ./reports
```

Run the comparison and the pass marks:

```sh
dotnet run -c Release --project examples/community/gokuljawahar-tax-jar/lab -- final ./tax-jar-data/catalog 2024-01-01 2026-12-01 ./tax-jar-data/final
```

### The 2020 to 2023 tests

These use their own folder, `tax-jar-old`. In PowerShell:

```powershell
dotnet run -c Release --project examples/community/gokuljawahar-tax-jar/lab -- fetch BTC,ETH,BNB,XRP,LTC,ADA,LINK,TRX 2019-09 2023-12 ./tax-jar-old
foreach ($c in 'BTC','ETH','BNB','XRP','LTC','ADA','LINK','TRX') {
  dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./tax-jar-old/catalog --file "examples/community/gokuljawahar-tax-jar/data/instruments/${c}USDT.instrument"
  dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./tax-jar-old/catalog --file "./tax-jar-old/${c}USDT-4h.csv" --kind bars --instrument "bx-market:v2/BINANCE/${c}USDT" --candle-series "bx-candle:v2/BINANCE/${c}USDT/hour/4/last/provider" --timestamp-format unix_ms
}
```

In Bash, replace the loop's first and last lines with `for c in BTC ETH BNB XRP LTC ADA LINK TRX; do` and `done`. Then:

```sh
dotnet run -c Release --project examples/community/gokuljawahar-tax-jar/lab -- quick ./tax-jar-old/catalog ./tax-jar-old/quick
dotnet run -c Release --project examples/community/gokuljawahar-tax-jar/lab -- control ./tax-jar-old/catalog ./tax-jar-old/control
```

The control test takes a few minutes. The files should match those in `trials/`.

## Limits

- 2020 to 2023 contains a huge rise, which favours holding.
- Today's tax rules are applied to older prices. India's 30% tax began in April 2022.
- The 1% TDS is left out. Fees reduce the taxed gain in the main version, which is slightly generous.
- Fills are the engine's estimate from candles: a buy halfway from the close to the high, a sell halfway to the low. Real fills will differ.
- Binance's 2020 to 2023 data misses one 4-hour candle (19 February 2020), and 10 more were cut short by outages. They were left as they are. The final period has no gaps.
- Tax paid stays in the simulated balance, but the strategy never trades it, and the "after tax" figures take it off.

## AI use

Claude Code wrote the code, tests and text, and ran the tests, under my direction.

**Do not trade this.** It is a research example, not tax or investment advice.
