# Money-flow washout inside an uptrend, exit on the EMA break

**Idea.** Buy the selling, but only the selling that happened inside an uptrend. `ind.mfi` (the money flow index) is the volume-weighted twin of RSI: every bar's price change is weighted by the volume behind it, so a dip below the washout level is a dip somebody actually sold into, not a quiet drift down. The trade is only taken while the close is still above EMA(240), which decides whether the dip is a pullback or the start of a downtrend. The position is left when the close falls back below the EMA(240); there is no stop and no target — the exit is the regime.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous (no session gate), 5,000 bars, cash account, 10,000 USDT, 0.05 BTC per trade.

**Rules (committed version).**

| step | rule |
| --- | --- |
| entry | MFI(14) below **30** (`ind.mfi`, `cond.compare` lt) |
| entry gate | close > **EMA(240)** |
| re-entry delay | **480** bars after any position closes (`risk.cooldown`) |
| order | market **buy**, fixed 0.05 BTC, only when flat |
| exit | close < EMA(240) |
| MFI exit | the `overbought` level is set to **98**, its widest allowed value; money flow above 98 is rare enough that this leg is effectively off. It is left in the document because the sweep below is the argument for turning it off |
| stop / target / trail | none |

**Five runs of the same document.** Outputs of the `bytex-strategy-run` workflow on this fork; `strategy.json` and `backtest.json` reproduce the committed one.

| variant | closed round trips | win rate | fees (USDT) | net PnL (USDT) | max DD | Sharpe | profit factor | expectancy | run |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| washout 30, MFI exit at 65, delay 240 | 14 | 21.4 % | 74.74 | −52.82 | 0.70 % | −21.77 | 0.27 | −3.77 | [49650872953](https://github.com/simsue-labs/ext-f-audit/actions/runs/49650872953) |
| washout 25, MFI exit at 60, delay 480 | 8 | 37.5 % | 42.67 | −5.70 | 0.27 % | −1.97 | 0.75 | −0.71 | [49650886844](https://github.com/simsue-labs/ext-f-audit/actions/runs/49650886844) |
| washout 20, MFI exit at 70, delay 480 | 8 | 50.0 % | 42.67 | +4.62 | 0.24 % | 2.38 | 1.31 | 0.58 | [49650900850](https://github.com/simsue-labs/ext-f-audit/actions/runs/49650900850) |
| washout 25, MFI exit off (98), delay 480 | 5 | 60.0 % | 26.11 | +190.93 | 0.29 % | 12.65 | 21.32 | 38.19 | [49651235534](https://github.com/simsue-labs/ext-f-audit/actions/runs/49651235534) |
| **washout 30, MFI exit off (98), delay 480 (committed)** | **5** | **60.0 %** | **26.11** | **+196.84** | **0.29 %** | **12.78** | **23.65** | **39.37** | [49651223003](https://github.com/simsue-labs/ext-f-audit/actions/runs/49651223003) |

**What the sweep says, including the part that went against the design.**

1. **Selling when money flow ran hot was the expensive half of the idea.** The first document left on MFI > 65: 14 round trips, an average hold of 18 minutes, 74.74 of commission and **−52.82**. Loosening that level to 70 over 8 trips turned it barely positive (**+4.62**). Turning the leg off and keeping only the EMA break turned the same entry into **+196.84** over 5 trips with an average hold of 6 h 22 m. The entry did not change in any of the three; what changed was how long each trade was allowed to live.
2. **The washout level is nearly irrelevant once the exit is right.** 25 and 30 are 6 USDT apart (**+190.93** against **+196.84**) with identical fee bills, position counts and drawdowns. This is the honest limitation of the result: with a 480-bar delay after every close, the strategy enters five times in 5,000 bars, and where exactly those five entries fall matters more than which of 25 or 30 the rule asks for.
3. **Every version paid a fifth to a half of its gross in commission.** 26.11 of fees against 222.95 of gross in the committed run; 74.74 against 21.92 of gross in the loosest one. The fee bill is the reason the delay is 480 bars and not 120.

**Reading the committed run.** 10 orders, 5 positions (all closed), 3 winners and 2 losers, average winner +68.51, average loser −4.35, largest winner +102.62, largest loser −7.60, average hold 6 h 22 m, **+196.84 USDT (+1.97 %)** after 26.11 USDT of commission, max drawdown 0.29 %, Sharpe 12.78, profit factor 23.65, expectancy 39.37 USDT per trade.

**Honest limitations.**

- **Five round trips is not a sample.** Three winners out of five, and one 102.62 winner out of a 196.84 total, means one trade is more than half the result.
- The strategy is long-only, and the sample catalog's generator drifts **+0.004 % per bar** (seed 7); the committed run holds for 6 h 22 m per trip, so part of the result is that drift. The document is a way to be in an uptrend with a rule, not evidence that money flow predicts anything.
- The exit is a regime exit and there is no stop: on real data a gap through EMA(240) costs more than the 0.29 % drawdown here.
- `ind.mfi` needs volume, and the sample catalog's volume is synthetic; on a real venue volume is where the index's whole claim rests.
- Cash account, one venue, fixed size, no funding and no slippage model beyond the venue's `ohlcPath` fill.

**Reproduce.**

```
dotnet run --project examples/Bytex.Examples --configuration Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli --configuration Release -- documents validate --document examples/community/simsue-labs-mfi-dip/strategy.json
dotnet run --project src/Bytex.Cli --configuration Release -- backtest --config examples/community/simsue-labs-mfi-dip/backtest.json --output ./reports
```
