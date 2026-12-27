# Bitcoin Hurdle

Did your altcoins beat simply keeping bitcoin? Most people never check, because prices are shown in dollars. This strategy keeps score in bitcoin. It starts with 1 BTC, holds a coin only while that coin is beating bitcoin, and waits in BTC the rest of the time.

The rules, the comparisons and what would count as success were written down in [RULES.md](RULES.md) and [pushed](https://github.com/EcstaceeLOR/bytex/commit/1b5c1c657e64c49d16ce7d132717dd84b38ba74b) before any backtest was run.

## Result

**It fell short of its own target, and it did not beat keeping bitcoin.**

![What 1 BTC became from 2019 to November 2026](chart.svg)

| Start of 2019 to end of November 2026 | BTC at the end | Deepest fall | Fees paid |
| --- | --- | --- | --- |
| Keeping 1 BTC | 1.0000 | 0% | 0 |
| **Bitcoin Hurdle** | **0.7149** | 71.5% | 0.0603 BTC |
| Altcoin holder: same coins, no rule | 0.6879 | 74.4% | 0.0021 BTC |

| Change in BTC | 2019 | 2020 | 2021 | 2022 | 2023 | 2024 | 2025 | 2026 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Bitcoin Hurdle | **-6.2%** | **+10.6%** | +18.8% | -26.9% | **-3.7%** | **-1.4%** | -15.1% | **-1.6%** |
| Altcoin holder | -53.4% | -19.3% | **+212.3%** | **+4.3%** | -41.8% | -9.5% | **+15.3%** | -7.6% |

- **Main claim: not met.** It needed more BTC than the altcoin holder overall, which it had by a small margin, and to be ahead in at least 6 of the 8 years. It was ahead in 5.
- **Does it beat keeping 1 BTC? No.** It ended with 28.5% less bitcoin.

The 2026 column covers January to November. Falls are measured in BTC from the highest daily value.

## What it shows

- **Neither way of holding the ten most traded altcoins kept up with bitcoin** over these eight years. That includes a big altcoin year: the holder more than tripled in 2021 and still finished behind.
- **The rule avoided the holder's worst years and missed most of its best one.** It lost 6.2% in 2019 and 3.7% in 2023, when the holder lost 53.4% and 41.8%. It made 18.8% in 2021, when the holder made 212.3%. Its own worst year was 2022, a year the holder came through slightly ahead.
- **It leaves a dying coin without knowing why.** It sold its last LUNA at a profit on 9 May 2022, four days before the pair stopped trading. The holder kept it to zero.
- **It is wrong most of the time.** Only 60 of 321 finished holdings made BTC. An average winner gained almost four times what an average loser cost (0.0377 against 0.0098 BTC), but there were more than four losers for every winner.

Use it as a yardstick, or as a base to improve. As it stands, it is not a reason to hold altcoins instead of bitcoin.

## The rules

| | |
| --- | --- |
| Market | Binance spot, coin/BTC pairs. The ten most traded each year, delisted ones included: 29 coins in all |
| Candles | One hour. The decision uses daily closes at 00:00 UTC |
| Buy | Daily close more than 2% above its 100-day average |
| Sell | Daily close more than 2% below its 100-day average, or the coin leaves the yearly list |
| Size | One tenth of the account per coin, measured when it is bought. Never topped up |
| Risk | No borrowing, no short selling. If a held coin is more than 25% below its last daily close at the end of any hour, it is sold. This happened 11 times |
| Costs | 0.1% per fill. A market order at a candle's close fills halfway to that hour's high or low. An order takes at most a tenth of an hour's volume |
| Stopped pairs | A holding in a pair that stops trading counts as zero |

RULES.md leaves a few practical points open. The strategy settles them like this:

- Sales go out one second after midnight and purchases one second later, so a purchase can use the bitcoin a sale has freed.
- When there is not enough bitcoin for every purchase, they share 98% of what is free. A purchase smaller than a tenth of its normal size is skipped.
- A pair with no candle for three hours is treated as halted, and no order is sent. After two days it counts as zero.
- Up to five days may be missing from the 100-day average, because the exchange has had outages.

## Other settings

These were named in RULES.md before the first run. All of them are here.

| Setting changed | BTC at the end | Deepest fall | Years ahead of the holder |
| --- | --- | --- | --- |
| None (the submitted rules) | 0.7149 | 71.5% | 5 of 8 |
| 50-day average | 1.2467 | 65.8% | 5 of 8 |
| 200-day average | 0.6594 | 60.4% | 5 of 8 |
| No hurdle (0%) | 0.7429 | 72.2% | 5 of 8 |
| 5% hurdle | 0.6092 | 75.4% | 5 of 8 |
| 0.3% fee (the holder ends at 0.6866) | 0.6280 | 73.4% | 5 of 8 |

Every setting was ahead of the holder in the same five years, so none of them meets the main claim. The 50-day average is the only one that ended above 1 BTC. It is one good result out of six, found by looking at all six, so it is not evidence that 50 days will work next. The submitted result stays the one that was chosen in advance.

## Reproduce it

You need the .NET 10 SDK and Python 3.9 or later. Run everything from the repository root. On Windows, use `python` for `python3`.

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/ecstaceelor-bitcoin-hurdle -c Release

# Download the candles, check them against Binance's published checksums and fill the catalog (about 10 minutes, 1,112 files)
python3 examples/community/ecstaceelor-bitcoin-hurdle/prepare_data.py data/bitcoin-hurdle src/Bytex.Cli/bin/Release/net10.0/bytex

# The strategy and the holder it is compared with
dotnet run --no-build -c Release --project src/Bytex.Cli -- --plugins examples/community/ecstaceelor-bitcoin-hurdle/bin/Release/net10.0 --log-level Warning backtest --config examples/community/ecstaceelor-bitcoin-hurdle/backtest.json
dotnet run --no-build -c Release --project src/Bytex.Cli -- --plugins examples/community/ecstaceelor-bitcoin-hurdle/bin/Release/net10.0 --log-level Warning backtest --config examples/community/ecstaceelor-bitcoin-hurdle/altcoin-holder.json

# Check both runs against the rules and print the yearly figures above
python3 examples/community/ecstaceelor-bitcoin-hurdle/check.py data/bitcoin-hurdle examples/community/ecstaceelor-bitcoin-hurdle/backtest.json
python3 examples/community/ecstaceelor-bitcoin-hurdle/check.py data/bitcoin-hurdle examples/community/ecstaceelor-bitcoin-hurdle/altcoin-holder.json
```

`other-settings.json` runs the same way. `pick_coins.py` rebuilds the yearly coin lists from the archive, and `chart.py` draws the chart.

Figures to look for in `result.json`, all in BTC:

| Field | Value |
| --- | --- |
| `totalOrders`, number of `fills`, `totalPositions` | 646, 818, 325 |
| BTC `totalPnl` | -0.28513624, so 0.71486376 at the end |
| BTC `totalCommissions` | 0.06034573 |
| BTC `maxDrawdownPercent` | 71.76, measured every hour |

`endingBalance` is lower because it leaves out the four coins still held on the last day.

- **Engine:** 1.0.1, commit `0cc833d`. No seed is used, and a second run gave the same result.
- **Data:** hourly candles from [Binance's public archive](https://data.binance.vision), September 2018 to November 2026. No account is needed, and no candles are included here. `prepare_data.py` prints a checksum over every archive file it used: `9181e27ea2f52bfae217fe5a9df4bfc387e1ced0942714ccfd3eaff6b5c2bda6`.

## How it was checked

`check.py` shares no code with the strategy or the Engine. From the raw prices it works out every order the rules call for, then compares those with the orders that were sent, along with the price, size limit and fee of every fill. The submitted run has no differences. When given runs with one wrong setting, one missing order or one price changed by 0.00000001 BTC, it reported them.

Two things to know:

- **One bug was fixed after the first run.** On 20 May 2021 a purchase was refused because an earlier one had cost more than expected. Purchases are now sized from the bitcoin actually left. The first run ended at 0.7176 BTC against 0.6846 for the holder, also ahead in 5 of 8 years, so the conclusion is the same.
- **In the 200-day run the account went 0.0004 BTC below zero** for the same reason, on the same day. `check.py` reports it.

## Limits

- Eight years is a short time for a rule that decides slowly, and single coins matter a lot. The holder's only sizeable gain came from BNB (0.46 BTC).
- The author knew the broad history of these markets when choosing the rules.
- It has only been run as a backtest. It does not load past candles by itself, so a live run would wait 100 days before its first decision.
- Sizes suit a small account. The volume limit slowed 172 fills even at 1 BTC.
- A pair can end because the coin was renamed or moved, not because it failed. Counting it as zero is deliberately harsh. It costs the holder 0.0030 BTC (MATIC, which moved to a new token in 2024) and the strategy nothing.
