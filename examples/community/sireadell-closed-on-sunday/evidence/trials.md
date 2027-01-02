# Every variant tried while designing the rule

From a research notebook in Python, before the code here was written. Prices to 31 December 2023 and nothing later. "Gain" is in cents for each
100 dollars. Figures in brackets are t values from weekly means. The Engine's own figures are in the README.

**What the work began as.** A regular buyer of coins who spreads the money over a week, and a rule for the better hour. 34 coins, dead ones
included, August 2017 to December 2023.

| # | Variant | Result | Kept? |
| --- | --- | --- | --- |
| 1 | Hourly reversal after 1, 2, 4, 8 hours | 0.5 to 1.9 an hour in 2018 to 2020, 0.5 in 2022 and 2023. It changed sign with a delay of 5 minutes | no |
| 2 | Buy below the average price of 6 to 168 hours | nothing beyond a few hours | no |
| 3 | Wait for a large hourly or daily fall | nothing. After strong days prices went on up | no |
| 4 | Minute of the hour, hour of the day | signs change between years | no |
| 5 | Twelve whole schedules against an even split: at once, at the end, limits at three widths, waiting for dips, above or below means, trend | -52 to +27, none with t above 0.8 except short reversal +5.0 (3.1) and a trend tilt +27 (2.6), which was +5 (0.2) over four weeks | no |
| 6 | Buy the coin that fell most against the others | 2.8 an hour in 2018 and 2019, 0.2 to 0.4 in 2022 and 2023: it was there and has gone | no |
| 7 | Staked ether against ether | 80 ETH a day, eight months of data | no |
| 8 | New listings | not tried: #3384 has it | no |

**Then the weekend, in pairs of currencies and gold.**

| # | Variant | Result | Kept? |
| --- | --- | --- | --- |
| 9 | Friday 21:00 to Sunday 21:00, then the next 12 or 24 hours, 16 markets | 14 of 16 turned back in the next 12 hours. The hours were fixed before this look and not searched | the idea |
| 10 | The same with one hour between the price that decides and the purchase, 15 markets | +2.4 (2.0). EUR 4.1, GBP 7.4, AUD 6.9, gold 4.6, TRY 6.5, BRL 5.5, RUB -3.9, NGN 1.6, ZAR 5.9, UAH 0.7, IDRT 1.0, BIDR 1.7, PLN 4.0, RON 16.1, ARS -7.4 | **the rule** |
| 11 | Six markets with a large, free home market: EUR, GBP, AUD, gold, TRY, BRL | +4.5 (4.4). **Chosen after number 10 was seen** | **the markets** |
| 12 | The four of them that still trade | +3.8 (2.4) without weeks of an unchanged price, +4.4 (3.9) with them | **the test** |
| 13 | The rule moved to the other six weekdays | -2.1 to +0.2 on 15 markets, -1.2 to +0.6 on six | control |
| 14 | 5 first hours by 8 second hours | 40 of 40 above 0, +1.0 to +4.9. 24 and 48 hours of waiting looked better than 12 | 12 kept: first value tried |
| 15 | 12 large coins | -7.4 (-0.9) | control |
| 16 | As a trade of its own, 24 cents of costs for a round trip | -0.6 (-0.1) after moves above 50, +14.5 (0.9) above 100 | no: cannot be traded alone |
| 17 | A monthly buyer who brings money forward after a cheap weekend | +12 to +14, but a shuffled signal gave up to +14 too | no |
| 18 | Filled at the hour's middle price, or at its highest both times | 4.5, 5.0 | robustness |
| 19 | The sign of each week turned at random, 20,000 times | none as large | robustness |
