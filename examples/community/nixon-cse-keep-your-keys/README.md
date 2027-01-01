# Keep Your Keys

Most backtests assume the exchange gives your money back. This one doesn't.

The money lives in the owner's own wallet. It visits an exchange only to swap, a small slice at a time, and the next slice leaves only after the last one is home. In the main run one of the three exchanges stops paying withdrawals on 8 November 2022 at 12:00 UTC, as FTX did.

**For:** someone who holds bitcoin and dollars for years in their own wallet and wants to follow a slow trend rule without leaving everything on an exchange.

## Result

BTC/USDT spot, 1 July 2022 to 30 November 2026, starting with $100,000. Every figure for this period comes from Bytex's reports and is filled in by `check.py`.

| Run | Final value | Written off | Most one exchange held | Deepest fall |
|---|---|---|---|---|
| **Keep Your Keys, FTX fails** | $297,476 | $871.28 | 4.0% | 27.1% |
| Same, nobody fails | $300,563 | $0.00 | 4.1% | 27.4% |
| Small test payment, then the rest; FTX fails | $308,512 | $873.85 | 31.7% | 27.3% |
| Everything split at once; FTX fails | $283,609 | $9,211.69 | 32.8% | 26.6% |
| All on one exchange that never fails | $319,911 | $0.00 | 100% | 27.5% |
| Holding bitcoin | $293,436 | none | none | 55.7% |

A second kind of failure is an exchange that pays small withdrawals and keeps large ones. Here the third exchange keeps anything over $1,500:

| Method | Final value | Written off |
|---|---|---|
| **Keep Your Keys** | $293,737 | $1,996.92 |
| Small test payment, then the rest | $279,465 | $10,021.33 |
| Everything split at once | $280,653 | $11,253.56 |

### Years the rules were not chosen on

The same rules, unchanged, were run on September 2018 to June 2022, with pass marks published before the run. **Four of the five marks passed and one failed.**

| | Bitcoin | Ether |
|---|---|---|
| Most one exchange held (test payment) | 4.1% (21.2%) | 4.1% (21.3%) |
| **Deepest fall (holding)**: the mark was 60% of holding's, **failed** | 54.5% (74.1%) | 55.1% (81.3%) |

The limit on what a failing exchange can take held up. The small fall in the first table did not: expect falls of more than half. [`UNSEEN_RESULT.md`](UNSEEN_RESULT.md) has every mark, including one that was barely tested and a mistake found in a comparison.

### Checking the figures

To check the first row of the first table against the submitted `result.json` (amounts in USDT):

| What | Value | Where |
|---|---|---|
| Account at the end, from 100,000 | 297,475.95 | `currencies[0].endingBalance` |
| Largest drawdown | 95,359.24 (27.10%) | `currencies[0].maxDrawdown`, `maxDrawdownPercent` |
| Trading fees | 9,439.27 | `currencies[0].totalCommissions` |
| Orders and fills | 1,462 and 1,526 | `totalOrders`, number of entries in `fills` |
| Transfers at $3 each | 2,839 | entries in `moduleCharges` whose `reason` ends in `: fee` |
| Kept by the failed exchange | $871.28 | the entry in `moduleCharges` whose `reason` ends in `written off` |

## Rules

1. **Trend.** Three questions, each deciding for one third of the money: is the daily close above its 50-day average, is it above its 200-day average, and, asked only when a month ends, is it above the close a year earlier? Yes means bitcoin, no means dollars. Days end at midnight UTC.
2. **Swap.** When the number of yes answers changes, the difference is swapped through three exchanges. The strategy acts on the hour.
3. **Slice size (the main risk rule).** An exchange first gets 1% of all the money. When that is home it may get 2%, then 4%, never more, and never a second slice while one is out. Every swap starts again at 1%.
4. **Late.** A slice is late when it has not been traded 2 hours after it was sent, or is not home 2 hours after it was asked back. That stops the exchange, and the slice is written off. The others finish the swap. If the exchange pays later, the money is added back and it starts again at 1%.
5. **Finished.** A swap ends when less than 0.25% of the money is left to move.

## Assumptions

- A transfer takes one hour and costs $3. The exchange fee is 0.1%.
- All three exchanges use Binance's prices. This tests an exchange failing, not price gaps between exchanges.
- Only the 5-minute candle ending on each hour is loaded, because the strategy acts on the hour. Bytex fills a market order sent at a candle's close partway to that candle's high or low, so short candles keep that cost realistic.
- Money on its way stays on the sender's books until it lands.
- Bitcoin bought on one exchange and sold on another leaves two offsetting positions in Bytex's report. The dollar total is right; ignore its win rate and open positions.
- A late slice is taken off the books, coins and all, and shown here at its dollar value that hour. When the stuck slice is bitcoin, Bytex shows the loss on its BTC line, not in its dollar total; `check.py` adds the two.

## Limits

- The small worst case is not free. When the exchange fails the way FTX did, a small test payment loses the same and ends higher, because it makes fewer transfers. But it leaves up to 20.8% of the money on one exchange, or 31.7% once the failed one is out and two share each swap. The second table shows what that can cost.
- The gain over the period is about the same as holding bitcoin. The smaller fall comes from the trend rules, not from the slices.
- $3 transfers are heavy for small accounts. Below about $100,000 a test payment makes more sense.
- The three trend rules were chosen on this same period. On earlier years the deepest fall was about twice as large. [`PASS_MARKS.md`](PASS_MARKS.md) holds the marks for that test, and [`unseen.py`](unseen.py) runs it.

## Reproduce

Engine 1.0.3, commit `3019939`, .NET SDK 10, Python 3.9 or newer. From the repository root, with `D=examples/community/nixon-cse-keep-your-keys`:

```sh
dotnet build $D/KeepYourKeys.csproj -c Release

# quick run: one 0.5 MB download, November 2022 only
python3 $D/get_data.py BTCUSDT 2022-11 2022-11 ./data-quick
sh $D/load.sh BTCUSDT ./data-quick ./catalog-quick
dotnet run -c Release --project src/Bytex.Cli -- --plugins $D/bin/Release/net10.0 backtest --config $D/quick/backtest.json --output ./reports

# expect a final value of $95,097 and $954.60 written off

# full run and comparisons
python3 $D/get_data.py BTCUSDT 2022-07 2026-11 ./data
sh $D/load.sh BTCUSDT ./data ./catalog-keep-your-keys
dotnet run -c Release --project src/Bytex.Cli -- --plugins $D/bin/Release/net10.0 backtest --config $D/backtest.json --output ./reports
dotnet run -c Release --project src/Bytex.Cli -- --plugins $D/bin/Release/net10.0 backtest --config $D/comparisons.json --output ./reports
python3 $D/check.py ./reports
```

`get_data.py` downloads Binance's public [5-minute BTCUSDT files](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/5m/), checks each against its published checksum and prints the SHA-256 of what it prepared. That should be `66198ee362e98ce4c077ca10d0dbb5aa6c07c53dc6e56c7b21e0ecf6899faf9c` for the full run and `d966e38eaf2060a2079c555071420c3e469a2a32af02bdc3599e58505fc97481` for the quick run. `check.py` recalculates each figure for 2022 to 2026 and fails if one differs; `unseen.py check` does the earlier years.

## Credits

The idea of slices that must come home first is from a design report by [mithileshofficial06](https://github.com/mithileshofficial06), whose own entry is [ExitPilot](https://github.com/BYTEX-TRADE/bytex/pull/6436). This entry was made with the help of an AI assistant (Claude), for code, tests and text.
