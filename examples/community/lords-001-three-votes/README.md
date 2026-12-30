# Three Votes

A daily BTC/USDT strategy that holds bitcoin only while at least two of three independent signs are good, and holds USDT
otherwise. Two of the signs do not come from the bitcoin chart: the price of one digital dollar in another, and the
price Americans pay.

| Final test, April 2025 to November 2026 | Three Votes | Holding bitcoin |
| --- | ---: | ---: |
| Return after fees | **+52.9%** | −26.6% |
| Largest drop from a peak | 21.3% | 51.2% |

The rules were committed before this test was run, and it was run once. In the earlier design period the strategy made
money but did much worse than holding bitcoin. Both periods are below.

## The idea

We keep our crypto money in USDT. It is a stablecoin, so there is no need to withdraw, and it is ready to buy another coin
when we want one. This strategy does the same: USDT is where it waits. That makes the health of the digital dollar worth
watching, and it became the first vote.

After each daily close (00:00 UTC) the strategy counts three votes.

| Vote | Counts when | Why it might matter |
| --- | --- | --- |
| **Calm dollar** | The distance of USDC/USDT from 1, averaged over 7 days, is no more than its 90-day average | USDT and USDC should both be worth a dollar. They drift apart when people hurry from one to the other |
| **American buyers** | The Coinbase BTC/USD price is further above the Binance BTC/USDT price than usual (7-day average above 90-day average) | Extra demand from the United States shows up there first |
| **Good moves** | Over 30 days, the squared daily gains add up to more than the squared daily losses | Large swings are not all bad. This asks which direction they went |

The first series is also needed for the second. Coinbase quotes dollars and Binance quotes USDT, so the Coinbase price is
multiplied by USDC/USDT before the two are compared. Without that, a move in USDT looks like American demand.

## Rules

- **Market:** BTC/USDT spot, long or flat, no leverage. One-day candles.
- **Entry:** two or three votes and no position. A market order for 95% of the free USDT.
- **Exit:** fewer than two votes. The whole position is sold at market.
- **Risk:** the exit is the only protection. There is no stop inside the day, so a crash between two closes is taken in full.
- **Missing data:** a day without all three candles is skipped.

## Results

From the Engine, starting with 10,000 USDT, a fee of 0.1% per order and one tick of slippage on every order.

| | Design: June 2023 to March 2025 | Test: April 2025 to November 2026 |
| --- | ---: | ---: |
| **Three Votes** | **+78.7%** | **+52.9%** |
| Largest drop | 24.9% | 21.3% |
| Sharpe ratio | 0.85 | 0.90 |
| Closed trades (winners) | 42 (17) | 20 (9) |
| Fees | 1,268.49 USDT | 496.44 USDT |
| Holding bitcoin (95% invested) | +208.1% | −26.6% |
| Calm dollar alone | +45.1% | +39.5% |
| American buyers alone | +74.5% | +43.0% |
| Good moves alone | +73.7% | +48.0% |

To check in `result.json` (the test, in USDT): final balance 15,286.27989963, largest drop 21.32%, 40 orders, 20 positions,
fees 496.44473587, no faulted strategy.

`check.py` recalculates the strategy without the Engine, in floating point and without slippage. It gives +78.7% and
+52.7%. It also asks how much the timing matters:

| | Design | Test |
| --- | ---: | ---: |
| Every trade one day late | +92.2% | +34.6% |
| Three times the fee | +52.5% | +41.6% |
| Same trades moved to other dates, median | +76.8% | −20.8% |
| Share of those the strategy beats | 52% | 97% |

## What this does and does not show

- **The test period suited it.** Bitcoin fell, and a strategy that is out of the market about half the time loses less in
  a fall.
- **The design period shows no timing skill.** The strategy beat only 52% of the shifted versions of itself, which is what
  luck would give.
- **Twenty trades are few.** The 97% is encouraging, not proof.
- **The combination beat each vote alone in both periods,** by a small margin.
- The 7, 90 and 30 days and the two-vote rule were chosen once and never tuned.
- Orders fill at the close that produced the signal. The one-day-late row shows what a slow reaction would cost.

## Data

| File | Source | SHA-256 |
| --- | --- | --- |
| `btcusdt.csv` | Binance public archive, BTCUSDT spot, 1d | `45f2a13c30ada6d8f4edac864d15faa7cdc6a2ce0ae464d9eb2f9efd9818947e` |
| `usdcusdt.csv` | Binance public archive, USDCUSDT spot, 1d | `73df09eea1fe1a6fce8b3a8095595d244cb2ddc11582bb66399d1f63880507a0` |
| `btcusd.csv` | Coinbase Exchange public candles, BTC-USD, 1d | `9c1dbed254f21f1cfc0135bc3614674a5769f20cd7d97c96626ec94d58c3b04e` |

13 March 2023 to 30 November 2026, 1,359 days each, acquired on 30 December 2026. The series start there because the archive has
no USDC/USDT days from late September 2022 until March 2023. Each candle is stamped with the time it closed. The files are
downloaded rather than included. No account or key is needed.

## Reproduce

Engine commit `0cc833d`, .NET SDK 10.0.405, Python 3.9 or later. From the repository root, in Bash (Git Bash on Windows):

```bash
example=examples/community/lords-001-three-votes
python $example/get_data.py ./three-votes-data

dotnet build $example/ThreeVotes.csproj -c Release
mkdir -p plugins && cp $example/bin/Release/net10.0/ThreeVotes.dll plugins/

for name in btcusdt usdcusdt btcusd; do
  market=$(echo $name | tr a-z A-Z)
  dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file ./three-votes-data/$name.json
  dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./three-votes-data/$name.csv --kind bars \
    --instrument bx-market:v2/SIM/$market --candle-series bx-candle:v2/SIM/$market/day/1/last/provider --timestamp-format unix_ms
done

# the final test, then the design period
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config $example/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config $example/backtest-design.json --output ./reports

python $example/check.py ./three-votes-data
```

Start with no `catalog` directory. The result is `reports/three-votes/result.json`. Only `runStarted`, `runFinished` and
`elapsedSeconds` differ between runs.

For one vote alone, set `votesNeeded` to 1 and two of `countCalmDollar`, `countAmericanBuyers` and `countGoodMoves` to `false`
in the payload. For holding bitcoin, set `votesNeeded` to 0.

This is an example for the Engine, not investment advice.
