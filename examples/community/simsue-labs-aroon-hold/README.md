# Aroon uptrend hold: enter on a fresh 25-bar high, leave on the EMA break

**Idea.** Aroon measures *when* the period's high and low were set, not how far price has moved from an average: Aroon Up is 100 × (25 − bars since the highest high) / 25, so it reads 100 on the bar that prints a new 25-bar high and falls with every bar that does not. That makes it a clock rather than a distance, and it is the one trend measure in the catalog that never looks at the size of a move. The document buys when Aroon Up is at or above 90 while Aroon Down stays at or below 30 — a fresh 25-bar high with no fresh low — and only while the close is above EMA(240). It leaves when the close falls back below EMA(240). There is no stop and no target: the exit *is* the stop.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous (no session gate), 5,000 bars, cash account, 10,000 USDT, 0.05 BTC per trade.

**Rules (committed version).**

| step | rule |
| --- | --- |
| entry | Aroon Up ≥ **90** (`ind.aroon`, period 25) — a 25-bar high set within the last three bars |
| entry gate | Aroon Down ≤ **30** — no 25-bar low in the recent past |
| regime gate | close > **EMA(240)** (`cond.compare`) |
| re-entry delay | **480** bars after any position closes (`risk.cooldown`) |
| order | market **buy**, fixed 0.05 BTC, only when flat |
| exit | close < EMA(240) |
| Aroon exit | the `downExit` level is set to **100**, its widest allowed value; Aroon cannot exceed 100, so `Aroon Down > 100` never fires and this leg of the exit is off. It is left in the document because the sweep below is the argument for turning it off |
| stop / target / trail | none |

**Five runs of the same document.** Outputs of the `bytex-strategy-run` workflow on this fork; `strategy.json` and `backtest.json` reproduce the committed one.

| variant | closed round trips | win rate | fees (USDT) | net PnL (USDT) | max DD | Sharpe | profit factor | expectancy | run |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Aroon exit at Down > 70, delay 120 | 24 | 25.0 % | 130.55 | −86.46 | 1.09 % | −29.45 | 0.38 | −3.48 | [49648707907](https://github.com/simsue-labs/ext-f-audit/actions/runs/49648707907) |
| Aroon exit at Down > 70, delay 480 | 9 | 11.1 % | 47.67 | −48.93 | 0.64 % | −13.31 | 0.22 | −5.44 | [49648733563](https://github.com/simsue-labs/ext-f-audit/actions/runs/49648733563) |
| entry Up ≥ 80, exit Down > 80, delay 120 | 25 | 20.0 % | 135.86 | −97.64 | 1.26 % | −22.20 | 0.38 | −3.79 | [49648721008](https://github.com/simsue-labs/ext-f-audit/actions/runs/49648721008) |
| Aroon exit off (100), delay 120 | 16 | 18.8 % | 84.43 | +36.20 | 0.75 % | 2.81 | 1.27 | 2.26 | [49649736792](https://github.com/simsue-labs/ext-f-audit/actions/runs/49649736792) |
| **Aroon exit off (100), delay 480 (committed)** | **5** | **80.0 %** | **28.91** | **+265.65** | **0.33 %** | **13.60** | **38.16** | **53.70** | [49649213022](https://github.com/simsue-labs/ext-f-audit/actions/runs/49649213022) |

**What the sweep says, including the part that went against the design.**

1. **The Aroon exit was the mistake, not the entry.** The idea came with the symmetric exit: leave when Aroon Down reaches 70, because the trend is over. The same document with that leg armed lost **−86.46** over 24 round trips; with the leg off it earned **+265.65** over 5. Aroon Down turns up after a single low within the last seven bars, which on a 1-minute series happens constantly, so the exit was cutting winners at the first shallow dip: average holding time fell from 7 h 26 m to about 28 minutes. The entry that measured *recency* of a high was fine; the exit that measured *recency* of a low was the thing that paid the fees.
2. **The re-entry delay was worth more than any entry setting.** With the exit off, a 120-bar delay gave back most of the gain (**+36.20** over 16 round trips, 84.43 of fees); a 480-bar delay kept the same entry rule and ended **+265.65** over 5 round trips, 28.91 of fees. Nothing about the entry changed between those two runs. Fourteen round trips stopped happening, and 55.52 USDT of commission stopped being paid.
3. **Widening the entry from 90 to 80 made it worse, not better.** The run with Up ≥ 80 and the exit at Down > 80 traded one more round trip than the 90/70 pair and earned 11.18 USDT less. A looser clock admits older highs, and an older high is a later entry.

**Reading the committed run.** 11 orders, 6 positions (5 closed, 1 open at the end), 4 winners and 1 loser, average winner +68.94, average loser −7.23, average holding time 7 h 26 m, **+265.65 USDT (+2.65 %)** after 28.91 USDT of commission against 294.56 USDT of gross, max drawdown 0.33 %, Sharpe 13.60, profit factor 38.16, expectancy 53.70 USDT per trade. The last position is still open when the 5,000 bars end, which is why the USDT balance (7,388.90) plus 0.05 BTC held is the account.

**Honest limitations.**

- **Five round trips is not a sample, and the four winners are one quarter.** The result says the *rule* — enter late in a confirmed uptrend, leave only on a regime change — did not fight the data. It does not say Aroon found an edge; a 480-bar delay leaves very little room for the entry to matter.
- The strategy is long-only and nearly always in the market over the second half of the run, and the sample catalog's generator has a **+0.004 % per-bar upward drift** (seed 7). Part of the result is that drift, exactly as in the slow-regime document in this set. A rule that holds 7 hours per trip on a drifting series will look good.
- There is no stop. A regime exit is a slow exit, and on real data a gap through EMA(240) costs more than the 0.33 % drawdown here.
- `ind.aroon` reads highs and lows, so on a 1-minute synthetic series with 0.1 % noise it flips sooner than it would on a higher timeframe; the 480-bar delay is doing most of the work of keeping that out of the result.
- Cash account, one venue, fixed size, no funding and no slippage model beyond the venue's `ohlcPath` fill.

**Reproduce.**

```
dotnet run --project examples/Bytex.Examples --configuration Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli --configuration Release -- documents validate --document examples/community/simsue-labs-aroon-hold/strategy.json
dotnet run --project src/Bytex.Cli --configuration Release -- backtest --config examples/community/simsue-labs-aroon-hold/backtest.json --output ./reports
```
