# After the Fed

Eight times a year, at 14:00 in New York, the US Federal Reserve publishes its interest rate decision. In the first 15 minutes Bitcoin's median range is 1.5%, against 0.3% to 0.4% in the weeks around it. This C# strategy stays out of that first reaction, records the range it leaves behind, and follows the first five-minute candle that closes outside it.

**Result: it lost money.** Over 39 trades from January 2021 to December 2026, 100,000.00 USDT became 99,679.41 USDT (-0.32%) after fees and slippage. I also ran the same rule one week before and one week after each meeting, when there was no Fed statement. The results are too noisy to tell the three apart, so I found no sign that a Fed statement makes a breakout more reliable.

The 90 minutes, 6 hours and 24 hours are round numbers. I give results for these timings only, and nothing here shows that they are the best ones.

## Rules

| | |
| --- | --- |
| Market | BTCUSDT perpetual on Binance, five-minute candles |
| When | The last day of each scheduled Fed meeting, listed in [`meetings.txt`](meetings.txt) |
| Watch | For 90 minutes after the statement, only record the highest and lowest price |
| Entry | In the next 6 hours, the first candle to close above the range buys at market. The first to close below it sells |
| Stop | A stop order on the far side of the range, placed as soon as the entry fills |
| Exit | The stop, or at market 24 hours after the statement |
| Size | 0.5% of the balance at risk between the closing price and the stop, and never more than 1x the balance |
| Limits | One trade a meeting. No trade if a candle of the watch is missing, or if the size is below the exchange's minimum |

If the exchange refuses the stop, the strategy closes the position at once. If the exchange refuses the closing order, the strategy sends it again on the next candle, until the position is closed.

I added the 1x limit after a first replay in Python. It only matters when the stop is less than 0.5% away from the closing price. That never happened in the 39 Fed trades, where the closest stop was 0.87% away. It cut 2 trades in the week before and 4 in the week after.

## Run it

You need the .NET 10 SDK and Python 3.9 or later. There is no key and nothing to install with pip, except `tzdata` on Windows. Run everything from the repository root.

```sh
# 1. Prices from Binance's public API (under a minute)
python examples/community/NishaadG-after-the-fed/fetch_data.py

# 2. A catalog the Engine can read
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./data/after-the-fed/catalog --file ./data/after-the-fed/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./data/after-the-fed/catalog --file ./data/after-the-fed/meetings.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT-PERP --candle-series bx-candle:v2/BINANCE/BTCUSDT-PERP/minute/5/last/provider --timestamp-format unix_ms

# 3. The strategy
dotnet build examples/community/NishaadG-after-the-fed/Bytex.Community.AfterTheFed.csproj
mkdir -p out/after-the-fed
cp examples/community/NishaadG-after-the-fed/bin/Debug/net10.0/Bytex.Community.AfterTheFed.dll out/after-the-fed/

# 4. The backtest, written to reports/after-the-fed/result.json
dotnet run --project src/Bytex.Cli -- --plugins ./out/after-the-fed backtest --config examples/community/NishaadG-after-the-fed/backtest.json --output ./reports

# 5. The same trades again, without the Engine
python examples/community/NishaadG-after-the-fed/check.py reports/after-the-fed/result.json
```

`backtest.json` lists each statement in UTC, because New York changes its clocks. `check.py` confirms those times against `meetings.txt`.

## Results

| | |
| --- | ---: |
| Starting balance | 100,000.00 USDT |
| Final balance | 99,679.41 USDT |
| Trades | 39 of 48 meetings (16 won, 23 lost) |
| Stopped out | 10 |
| Fills | 78 |
| Maximum drawdown | 4,149.21 USDT (4.11%) |
| Worst trade | -595.39 USDT (28 October 2026) |

Where the money went, in USDT:

| | |
| --- | ---: |
| Before costs | +1,240.18 |
| Slippage | -683.35 |
| Fees | -877.42 |
| **Total** | **-320.59** |

### Is it the Fed?

`check.py` runs the same rule at the same New York time one week before and one week after every meeting. R is the amount at risk on a trade, so +0.1 R is a tenth of it.

| | Trades | Won | Stopped | Total, USDT | Average | 95% interval | Average without the best trade |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **Fed meetings** | 39 | 16 | 10 | -320.59 | -0.013 R | -0.35 to +0.39 R | -0.161 R |
| One week before | 45 | 16 | 24 | +4,366.22 | +0.188 R | -0.38 to +0.89 R | -0.048 R |
| One week after | 47 | 12 | 33 | -417.11 | +0.050 R | -0.57 to +0.78 R | -0.184 R |

**One trade decides each average.** Without its best trade, every row is negative.

**These samples cannot tell the three apart.** All three intervals include zero. The Fed average is 0.200 R below the week before, but the 95% interval for that gap runs from -1.00 to +0.51 R. So I would not trade the weeks before a meeting on this either.

The intervals are bootstraps: `check.py` redraws the trades 10,000 times with a fixed seed. One week after lost USDT but gained R, because the 1x limit cut the size of its best trade (+10.84 R).

The Fed trades do differ in one way. The first 90 minutes set a wider range: the typical (median) stop is 2.4% away, against 1.0% in the week before and 0.9% in the week after. So the stop is hit less often.

### Splits

| | Trades | Won | Total, USDT | Average |
| --- | ---: | ---: | ---: | ---: |
| 2021 to 2023 | 17 | 7 | -1,613.07 | -0.190 R |
| 2024 to 2026 | 22 | 9 | +1,292.49 | +0.124 R |
| Bought | 18 | 4 | -3,225.30 | -0.360 R |
| Sold | 21 | 12 | +2,904.71 | +0.285 R |

Selling looks better than buying, but most of that profit is one trade: 28 January 2026 made 2,725.86 of the 2,904.71 USDT. I noticed the difference only after seeing the results, so it is something to test on future meetings, not a finding.

## What the run assumes

- **Fees:** 0.05% on every fill, Binance's standard taker rate.
- **Slippage:** the Engine fills a market order halfway between the close and the extreme of the candle the order pushes towards. A stop fills at its own price, or at the open if the market jumped past it.
- **Order of prices inside a candle:** it makes no difference here. `ohlcPath`, `highFirst` and `lowFirst` give the same fills.
- **Funding:** not charged, because `catalog import-csv` does not take funding rates. `check.py` works it out from the real rates: it would have cost another 12.88 USDT.
- **Old prices:** Binance quoted this contract in cents until early 2022. The import rounds those prices to today's 0.1 tick.
- **Seed:** the run uses no random numbers.

## Limits

- **I have not run it live.** Everything above is a backtest.
- **The 24-hour exit needs a candle.** The strategy acts when a candle closes. If the prices stop coming, the position stays open behind its stop until the next candle.
- **A restart needs saved state.** If the node stops without closing its trade, the strategy can only find that trade again when the node saves its orders and positions ([how](../../../docs/concepts/live.md#persistence)). It then keeps the 24-hour exit, or closes on the next candle if that time has passed.
- **A loss can be more than 0.5%.** Fees and slippage come on top. The 10 stopped trades lost between 0.52% and 0.60% of the balance, and the worst trade of all was one of them, at 0.60%. Every stop here filled at its own price. In a fast market it can fill at a worse one.
- **Nine meetings had no trade.** At all nine, no five-minute candle closed outside the range within the 6 hours. None was left out for missing candles or for its size.

## Checks

- `check.py` replays the rule without Engine code. All 78 fills match on time, side, size and price, and so does the final balance.
- Two runs gave identical fills, orders and positions. Two downloads gave identical files.
- Engine 1.0.1, commit `0cc833d`.

| Data file | Rows | SHA-256 |
| --- | ---: | --- |
| `meetings.csv` | 15,552 | `3ea3125813c03150da114244fd5555f3f73514930299f18ebfd3b5dae59b04cb` |
| `week-before.csv` | 15,552 | `a65211ee8fd75deace8f3b246df433a2fd4528ed242c7c5d8253ee03b81c8d20` |
| `week-after.csv` | 15,552 | `a2ec50a0912ab20259827780bfac5aa75ac35c938ef3fefb2b61fe9016ff689d` |
| `funding.csv` | 144 | `153e44e5a09cf954f0d9cf5d0f87f2d58655162975f3002dac20dd87d21de14a` |

## Files

| | |
| --- | --- |
| `AfterTheFed.cs` | The strategy and its settings |
| `AfterTheFedPlugin.cs`, `Bytex.Community.AfterTheFed.csproj` | What `--plugins` loads |
| `backtest.json`, `result.json` | The run, and the Engine's own result |
| `meetings.txt` | Meeting dates, from the Federal Reserve |
| `fetch_data.py`, `check.py` | The data and the independent replay |
