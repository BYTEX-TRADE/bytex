# Tax Jar: an experiment that failed

**In 32 of 80 tax years tested, the trader lost money and still owed tax.**

"Lost money" means the year's finished trades came to a loss before tax, after trading fees. In India each winning crypto sale is taxed at 30% plus 4% cess, 31.2% in all, and losing sales do not reduce it. In 7 more of the 80 years there was a profit, but the tax was bigger. That makes 39.

> **Do not trade this.** The stopping rule failed its test. This is a research example, not tax or investment advice.

Tax Jar puts the tax from each winning sale in a jar, and stops buying when the jar is bigger than the year's profit. To see if that picks good times to stop, its pauses were moved to random dates, 200 times for each of 16 tests:

| Against the middle random run | Result | Needed |
| --- | --- | --- |
| Smaller worst fall | **11 of 16: failed** | 12, set before the run |
| More final money | 6 of 16 | reported only |

So its smaller falls may just come from trading less.

What the 80 are:

- They are coin-and-rule tax years of the plain trend rule, without the jar: 8 coins x 2 trend rules x 5 Indian tax years. They are not 80 separate years.
- The coins move together, so these are far fewer than 80 independent results. The 2022-23 crash alone gives 15 of the 32.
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

Every version tried is in [trials/TRIALS.md](trials/TRIALS.md).

## Final run, January 2024 to November 2026

Not run yet. The rules, settings and pass marks are locked in [RULES.md](RULES.md). It puts at most 25% of the account in each of BTC and ETH. That size was chosen for safety, not from results.

## Limits

- 2020 to 2023 contains a huge rise, which favours holding.
- Today's tax rules are applied to older prices. The 30% tax began in April 2022.
- The 1% TDS is left out. Fees reduce the taxed gain in the main version, which is slightly generous.
- No price after 2023 has been used so far.

Built with AI help (Claude Code).
