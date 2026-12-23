# Claim on trial

A strategy that says in advance how much it makes per trade, tests that claim on its own closed trades, and **stops itself for good when the trades have refuted it**. The entry rule is an ordinary channel breakout. What is new here is the stop.

**Market** Binance spot BTC/USDT, 4-hour candles, January 2020 to November 2026.
**Result** The claim, +0.25R a trade after costs, was refuted on 20 September 2021 after 135 trades. The account stood at 104,053.55 USDT from 100,000 (+4.05%), largest drawdown 4,777.18 USDT (4.40%), and nothing was bought in the five years after. A breakout rule that does not keep its promise is the finding, not a failure of the run.

## Idea

Most strategies have a stop for a trade and none for themselves. The usual substitute, "switch it off after a 10% drawdown", cannot say how often it switches off something that works. This one can: **if the claim is true, the chance that it is ever stopped is at most 10%**, however long it runs and although it is checked after every trade.

## Rules

R is the distance from the signal close to the stop: 2 × ATR(20).

| | |
|---|---|
| Buy | flat, and a close above the highest high of the previous 20 candles. Market order |
| Stop | stop-market order 1R below |
| Target | limit order 1R above. Whichever fills first cancels the other |
| Size | 0.5% of the free USDT balance at risk, and no more than 25% of it in the position |
| Quit | see below. No new entry, ever; the orders of an open trade stay |

## The test

Evidence starts at 1. A closed trade that made `r` times its risk, after fees, multiplies it by

```text
1 - 0.25 × (r - 0.25)
```

so a loss of 1R takes it up by 1.3125 and a gain of 1R down by 0.8125. The strategy quits when evidence reaches 10. While the claim holds, the expected factor is at most 1 and evidence is never negative, which makes it a supermartingale. Ville's inequality then bounds the chance of ever reaching 10 by 1/10. It assumes nothing about the shape of the returns except an upper limit (4.25R), which the target order keeps far away.

How long it takes, computed exactly for trades of +1R and -1R:

| True average per trade | Ever stopped (first 1,500 trades) | Stopped within 100 | Half are stopped by trade |
|---|---|---|---|
| +0.25R, claim true | 8.9% | 6.4% | never |
| +0.20R | 25.5% | 13.9% | never |
| +0.10R | 96.9% | 42.6% | 125 |
| 0 | 100% | 76.9% | 55 |
| -0.10R | 100% | 95.4% | 35 |

The arithmetic is decimal without a logarithm. The evidence is saved and loaded with the strategy state, so a restart does not give the claim a second life.

## Was stopping worth it?

The same rule and numbers with the stop off, on this market and on three it was not written for:

| Market | With the stop | Trades | Stopped | Never stopped | Trades |
|---|---|---|---|---|---|
| **BTC/USDT** (submitted) | **104,053.55**, drawdown 4.40% | 135 | 2021-09-20 | 104,278.95, drawdown 11.84% | 469 |
| ETH/USDT | 108,799.21, drawdown 8.00% | 196 | 2022-06-07 | 101,038.54, drawdown 14.26% | 484 |
| BNB/USDT | 109,147.28, drawdown 4.78% | 208 | 2022-10-18 | 102,543.33, drawdown 12.73% | 494 |
| XRP/USDT | 106,182.74, drawdown 4.37% | 168 | 2022-06-08 | 99,894.93, drawdown 14.34% | 446 |

On the submitted market stopping cost 225.40 USDT and avoided a drawdown more than twice as deep. On the other three it kept 6,288 to 7,761 USDT. The four move together, so this is less than four independent results.

Every number (20, 20, 2, 0.5%, 25%, 0.25, 0.25, 10%) was set before the first backtest and none was changed after it.

## Reproduce

Engine commit `0cc833d`, .NET SDK 10.0.100. From the repository root:

```sh
EX=examples/community/ryugi62-claim-on-trial
dotnet test $EX/Tests/ClaimOnTrial.Tests.csproj
dotnet build $EX/ClaimOnTrial.csproj -c Release
mkdir -p claim-plugin && cp $EX/bin/Release/net10.0/ClaimOnTrial.dll claim-plugin/

python3 $EX/prepare_data.py claim-data
for S in BTCUSDT ETHUSDT BNBUSDT XRPUSDT; do
  dotnet run --project src/Bytex.Cli -- catalog add-instrument --path claim-data/catalog --file claim-data/$S.json
  dotnet run --project src/Bytex.Cli -- catalog import-csv --path claim-data/catalog --file claim-data/$S.csv --kind bars --instrument bx-market:v2/BINANCE/$S --candle-series bx-candle:v2/BINANCE/$S/hour/4/last/provider --timestamp-format unix_ms
done

dotnet run --project src/Bytex.Cli -- --plugins ./claim-plugin backtest --config $EX/backtest.json --output ./reports
python3 $EX/compare.py dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll   # the table above
```

`prepare_data.py` uses only the Python standard library, needs no account, and checks every monthly file against the SHA-256 Binance publishes beside it. 15,155 rows each:

| File | SHA-256 |
|---|---|
| `BTCUSDT.csv` | `ca08b98a69b4605a77e1c5d9b3d1d28dfc412ee6908880db3108b1dd85ff78d1` |
| `ETHUSDT.csv` | `7e8ec0c02dc671e42fdb6d894178c6a3cf14d46ac2f5ef037398b90ea626dbff` |
| `BNBUSDT.csv` | `d0dc595e50269671a0ac4a970dd2c62bad91c357e81476d3e38330f1c6f3e023` |
| `XRPUSDT.csv` | `9106526040d252263e33e16b2fb905803969df28e8596c6ced159e330bad0c9c` |

In `result.json`: 405 orders, 135 positions (76 won, 59 lost), ending balance 104,053.54533188 USDT, commissions 3,998.23236842 USDT, largest drawdown 4,777.17921739 USDT, no open position. Two runs gave the same file except for `runStarted`, `runFinished` and `elapsedSeconds`. Fees are 0.1% on both sides; candles are replayed open, high, low, close.

The tests check the evidence against hand arithmetic, the 10% bound and the detection table's direction by exact enumeration, saving and loading, and the strategy in the engine on a market where every breakout fails.

## Where it fails

- **It is slow.** Telling +0.10R from +0.25R takes about 125 trades. A claim close to the truth takes longer still.
- **Good years are remembered.** A strategy that worked for 300 trades and then broke has banked evidence in its favour and is stopped late. The test answers "is the claim true of this strategy", not "is it still true".
- **The claim has to be made before the trades.** Lowering it after a refusal, or starting again with a new instance, voids the 10%.
- Entries fill one tick above the close here and stops exactly at their trigger. A live stop fills worse, which would refute the claim sooner.
- Within a 4-hour candle the path is assumed, so a candle that touches both stop and target may be scored the wrong way.

Research and backtesting only, not advice. Written with the help of an AI coding assistant; every figure comes from the runs above.
