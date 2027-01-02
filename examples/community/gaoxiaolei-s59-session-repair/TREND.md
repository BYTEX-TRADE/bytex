# Can slower entries cover two fills?

**No signal cleared the fixed test.** The best held-out mean among the three primary rules was −4.17 USDT per trade for alignment. Omitting its profit target turned a development gain of 3,777.87 USDT into a held-out loss of 5,130.55 USDT. Keep these experiments optional. The stock session-repair document, sample and engine are unchanged.

[Protocol](trend-plan.md) · [Exploratory exit comparison](trend-extension.md) · [Signal data](trend-marks.csv) · [210 engine runs](trend-runs.csv) · [Reproduce](#reproduce)

## 1. Measure the signal before managing the trade

Development covers 2022–23 BTC, ETH and SOL. The holdout covers 2024–25 LINK, DOGE, DOT and AVAX. All are USDT spot pairs. The four holdout assets were unused in the earlier studies. Calendar dates overlap earlier research on other coins and assets can move together. These are retrospective simulations.

The [optional node](Brake/TrendNode.cs) reads closed 15-minute candles. It decides on the hour and emits a pulse at the next quarter-hour close. All entries wait for at least 72 hours through the most recent completed four-hour candle. Each rule ignores new signals until the delayed entry plus 48 hours has passed, including after an early exit or a veto. The last two days of a block cannot start a new position.

- **Compression breakout** requires the preceding 12-hour range to be no more than half the 48-hour range, followed by a close above the last 24 hours’ high. The breakout hour is excluded from all three windows.
- **Trend pullback** requires the six-period mean of four-hour closes above the eighteen-period mean. The hourly close crosses back above its twelve-period moving average.
- **Alignment** uses the same four-hour uptrend. The hour must close above the high of the preceding six hours and the last 15-minute close must exceed the preceding 15-minute high.

The table follows prices for 48 hours from the delayed entry. Net marks deduct a tick on each side and proportional costs on both adjusted prices. A basis point is 0.01%. Each average pools individual marks. The hourly reference uses all eligible hours and overlaps heavily.

| Signal | Development marks | Net bp | Holdout marks | Gross bp | Net bp |
|---|---:|---:|---:|---:|---:|
| Hourly reference | 51,471 | −17.89 | 69,216 | +3.78 | −20.42 |
| Compression breakout | 407 | −52.26 | 615 | +0.78 | −23.41 |
| Trend pullback | 541 | +8.97 | 706 | +18.66 | −5.55 |
| Alignment | 377 | +59.07 | 536 | +16.44 | −7.76 |

Pullbacks and alignment improved on the hourly reference in the holdout. Neither covered the modeled round trip. Marks ignore stops, target orders, quantity and liquidity.

## 2. Put the same signals through Bytex

Each asset-year starts with 100,000 USDT in its own cash account. Net results sum across accounts without compounding. Size is limited to 5% of free cash, 5,000 USDT at the decision price and one million units, rounded down to six decimals. The [brake](Brake/SessionBrake.cs) halves size at 0.5% closed-equity drawdown, halts at 1% and pauses until UTC day +3 after three losses. A realized threshold cannot guarantee a maximum drawdown. Exits use a 2% stop, 4% target and 192-bar timeout.

Each fill pays 10 bp commission and a 2 bp proportional slippage allowance through the percent fee model. The engine reports the combined 12 bp as commission. The stress run doubles those two components. Both settings also use probSlippage=1 for one adverse tick on eligible market fills. Simulation ticks are 0.01 for BTC and ETH, 0.000001 for DOGE and 0.0001 otherwise. No historical spread or order book reconstruction. OHLC data cannot resolve the true intrabar sequence.

| Holdout with brake | Trades | Net USDT | Net / trade | Profitable blocks | Lower bound / trade | Double-cost net |
|---|---:|---:|---:|---:|---:|---:|
| Compression breakout | 435 | −3,982.76 | −9.16 | 1/8 | −21.16 | −6,282.76 |
| Trend pullback | 392 | −5,703.95 | −14.55 | 1/8 | −26.11 | −8,226.00 |
| Alignment | 421 | −1,754.53 | −4.17 | 3/8 | −14.49 | −5,355.17 |

Alignment generated 2,193.85 USDT before proportional charges, with tick effects already included. Those charges cost 3,948.38 USDT. The brake lowered its worst block drawdown from 2,505.03 to 1,090.70 USDT. It also cut the breakout drawdown from 1,754.73 to 1,134.38 USDT but worsened that strategy’s total net from −10.14 to −3,982.76 USDT. Changing costs or the brake changes the trade sequence.

## 3. Check whether the development result holds up

![Net USDT per trade by signal, sample and exit](trend.svg)

The original rules were fixed locally before computing returns. The extra comparison was added after seeing development results and before downloading the holdout. It removes only the target, retaining the stop, timeout and brake for every signal. It is ineligible for promotion.

| No target, exploratory | Development net USDT | Holdout net USDT | Holdout double-cost net |
|---|---:|---:|---:|
| Compression breakout | −1,636.69 | −6,855.38 | −7,125.88 |
| Trend pullback | −2,846.47 | −5,567.98 | −6,466.19 |
| Alignment | +3,777.87 | −5,130.55 | −6,608.26 |

All three profitable alignment blocks without targets came from 2023. All three 2022 blocks lost money. Only LINK in 2025 finished positive in the eight-block holdout. The apparent benefit of extending winners did not generalize.

The primary lower bound resamples calendar months jointly across assets by entry month, including empty months. The code takes the 1.667th percentile of 10,000 draws with seed 2718, splitting the one-sided 5% error budget across three comparisons. Only 24 months are available per sample. The interval is approximate and cannot account for all prior research. No primary signal passed either sample. No adjustment was made to trade rules after opening the holdout.

## Reproduce

Follow the [pinned checkout](README.md#reproduce) at Bytex 1.0.1 with .NET 10 and Python 3.10+. Run from the engine root. Use a fresh output directory. The script checks [168 monthly hashes](trend.sha256) against archived [Binance public spot candles](https://data.binance.vision/?prefix=data/spot/monthly/klines/). Place the named ZIPs in the output directory’s cache subdirectory for offline use.

```sh
set -e
entry=examples/community/gaoxiaolei-s59-session-repair
dotnet build -c Release -m:1
dotnet test "$entry/Brake.Tests" -c Release -m:1
python3 -B -m unittest discover -s "$entry"
python3 -B "$entry/trend_replay.py" ../trend-synthetic
for sample in dev test; do
    for phase in signals engine verify; do
        python3 -B "$entry/trend.py" "$phase" "$sample" --root ../trend-study --jobs 3
    done
done
python3 -B "$entry/trend_chart.py" > ../trend.svg
```

- The archive reader converts 2025 microseconds and prior milliseconds to exclusive right edges. Six missing 15m slots per development asset on March 24, 2023 include one shortened zero-volume candle per pair. Gaps restart the lookback. Omit 144 hourly reference marks and four signal marks crossing gaps. The engine uses the actual observed bars, so a timeout across a gap can be longer than 48 hours. All eight holdout blocks have complete clocks.
- The [runner](trend.py) writes signal timestamps, generated JSON documents, configurations, orders, fills, positions and results under each asset-year. The five arms are cap, brake, stress, uncapped_target and uncapped_stress. Only the final two remove the target. The two published CSVs must agree with the regenerated rows. A failed investment criterion is printed separately from software test failures.
- The independent Python clock checks the C# entries. The verifier reconciles quantities using free cash, closed equity, per-fill USDT rounding and ending balances. During holdout verification it was extended to handle partial orders and use the venue balance for sizing. These changes only affect auditing. Fifteen held-out orders filled in multiple pieces across the 120 runs. The [synthetic replay](trend_replay.py) verifies identical first fills followed by opposite tails, with full and split execution.
