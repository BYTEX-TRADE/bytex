# Pass marks for the unseen test

Written before the test was run. The rules were chosen on July 2022 to November 2026. The test runs them unchanged on September 2018 to June 2022, for bitcoin and for ether. The earlier year only warms up the averages. The result is published whether it passes or not. Each mark must hold for both coins.

| # | Mark | Can it fail? |
|---|---|---|
| 1 | Whichever hour an exchange dies, the worst loss is 4.5% of the money or less. March 2020 is in this period. | Yes |
| 2 | The yearly cost against one exchange that never fails is 2.5% or less. | Yes |
| 3 | The deepest fall is at most 60% of holding's. | Yes |
| 4 | With one exchange frozen on the real dates of the two freezes below, 1.1% or less is written off, and every swap decided during the freeze still moves at least 95% of what it moves when nobody fails. | Yes |
| 5 | The worst loss is at most half of the test payment's. | Unlikely: it follows from the 4% cap |

How they are measured:

- Mark 1 is the largest slice any exchange held, as a share of all the money, in the run where nobody fails. An exchange never holds more than one slice, so that is the most a failure at any hour could take.
- Mark 4 is 1.1%, not 1%, because a 1% slice can gain a little value in the hours before it is given up.
- If no swap falls inside a freeze, mark 4 passes without proving anything, and the result will say so.

The freezes, in UTC:

| Exchange | Stopped paying | Paid again | Sources |
|---|---|---|---|
| KuCoin | 25 Sep 2020, 19:20 | 7 Oct 2020, 08:00 | [Its wallet server was closed at 03:20 (UTC+8)](https://www.kucoin.com/news/en-kucoin-ceo-livestream-recap-latest-updates-about-security-incident). [The notice reopening bitcoin and ether](https://www.kucoin.com/news/en-btc-eth-usdt-deposits-and-withdrawals-now-open) is stamped 16:00 with no time zone; UTC+8 is assumed. |
| OKEx | 16 Oct 2020, 03:00 | 26 Nov 2020, 08:00 | [Its notice: suspended at 11:00 Hong Kong time](https://web.archive.org/web/20201016120000/https://www.okex.com/support/hc/en-us/articles/360051090391). [Reopened at 08:00 UTC](https://bravenewcoin.com/insights/okex-withdrawal-suspension). |

`unseen.py` fetches the prices, writes the run configurations and works out every mark:

```sh
D=examples/community/nixon-cse-keep-your-keys
python3 $D/unseen.py prepare
for pair in btc:BTCUSDT eth:ETHUSDT; do
  sh $D/load.sh ${pair#*:} ./unseen/${pair%:*} ./unseen/${pair%:*}/catalog
  dotnet run -c Release --project src/Bytex.Cli -- --plugins $D/bin/Release/net10.0 backtest --config unseen/${pair%:*}/runs.json --output ./reports
done
python3 $D/unseen.py check ./reports
```
