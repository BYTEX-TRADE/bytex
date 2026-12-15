# Stretched-below-VWAP fade, held for several bars

**Idea.** The daily VWAP is the price at which the day's volume has traded, so a close under it is a claim that the last hour of sellers is being paid less than the day's average. That claim is worth a trade only when it has been made repeatedly: a single bar under the band is a burst, while price that keeps closing under the band has been pushed away from the volume-weighted price for long enough that the move back to VWAP is worth the round trip. The document therefore asks for **two things at once** — a close under the VWAP's lower band, and that same condition to hold for several bars — and takes the position out at the VWAP line itself.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous (no session gate), 5,000 bars, cash account, 10,000 USDT, 0.05 BTC per trade.

**Rules (committed version).**

| step | rule |
| --- | --- |
| band | daily VWAP with bands at **3.0 σ** of the last **120** bars |
| stretch | close **below the lower band** |
| persistence | the close has been below the lower band for **5** bars in a row |
| warmup guard | the band's `ready` output must be true, so no trade before the deviation window is full |
| cooldown | no entry for **240** bars after any position closes |
| order | market **buy**, fixed 0.05 BTC, only when flat |
| stop | **2.0 × ATR(14)** below the fill |
| target | the **VWAP line** (a level, not a multiple of risk) |
| time stop | **180** bars |
| trail | off: the target at VWAP is the exit and a trail would fight it |

**Five runs of the same document, one thing changed at a time.** All five are outputs of the `bytex-strategy-run` workflow on this fork, each linked below; `strategy.json` and `backtest.json` in this folder reproduce the committed one.

| variant | round trips | win rate | fees (USDT) | net PnL (USDT) | max DD | Sharpe | profit factor | run |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 2.0 σ, held 5 bars | 4 | 0.0 % | 20.57 | **-51.28** | 0.57 % | -11.60 | 0.00 | [49634698279](https://github.com/simsue-labs/ext-f-audit/actions/runs/49634698279) |
| **3.0 σ, held 5 bars (committed)** | **2** | **50.0 %** | **9.91** | **+8.04** | **0.19 %** | **7.94** | **1.66** | [49638008542](https://github.com/simsue-labs/ext-f-audit/actions/runs/49638008542) |
| 2.0 σ, no persistence test | 4 | 0.0 % | 20.61 | -42.89 | 0.43 % | -12.46 | 0.00 | [49635182310](https://github.com/simsue-labs/ext-f-audit/actions/runs/49635182310) |
| 2.0 σ, entry on the reclaim of the band | 4 | 25.0 % | 20.63 | -30.18 | 0.42 % | -13.74 | 0.16 | [49636486791](https://github.com/simsue-labs/ext-f-audit/actions/runs/49636486791) |
| 2.0 σ, reclaim only after 30 bars below | 0 | — | 0.00 | 0.00 | 0.00 % | — | — | [49635600551](https://github.com/simsue-labs/ext-f-audit/actions/runs/49635600551) |

The committed parameters were run twice and produced the same numbers both times (+8.04, 6 orders, 2 positions): [49635176903](https://github.com/simsue-labs/ext-f-audit/actions/runs/49635176903) and [49638008542](https://github.com/simsue-labs/ext-f-audit/actions/runs/49638008542). The sample catalog is the repo's own deterministic random walk (seed 7), so the numbers are checkable.

**What the sweep says.**

1. **The fee bill, not the entry, decides these four results.** One round trip costs 0.2 % of a 2,500 USDT leg, about 5 USDT, and the average win on a fade to VWAP is smaller than that. Every variant that traded four times ended between -51.28 and -30.18 with 20.57 to 20.63 USDT of commission; the only variant that ends up is the one that traded twice.
2. **The persistence test is what makes the stretch selective.** Removing it (third row) traded the same four times as the first row and changed nothing except which four: -51.28 becomes -42.89. Widening the band to 3.0 σ while keeping the persistence test is what removed two of the four round trips.
3. **Triggering on the reclaim instead of the stretch loses the information that pays.** Waiting for price to close back above the band (fourth row) does avoid catching the fall, but it also gives up the part of the move where price travels back to VWAP: same four round trips, one winner instead of none, and still -30.18.
4. **A same-bar streak test cannot gate a crossing, and the document format says so quietly.** The fifth row was meant to be "reclaim the band after 30 bars below it". It produced no trades at all: `cond.holdFor` is evaluated on the current bar, and on the bar where the close crosses back above the band the "below" condition is already false, so the streak and the crossing can never both be true. Anyone wiring a persistence test in front of a `cond.cross` node hits this; the fix is to put the streak on the state the crossing leaves (the band reclaim of row four) or to gate on something that is still true after the crossing.

**Reading the committed run.** Two round trips, one win of 45.83 USDT and one loss, and 9.91 USDT of fees: +8.04 net, 0.19 % max drawdown, Sharpe 7.94 and profit factor 1.66. Those are two samples. The Sharpe of 7.94 is arithmetic on two trades, not evidence of an edge, and the README says so on purpose: what this folder demonstrates is a mechanism and a way to measure it, not a profitable strategy. On 5,000 one-minute bars a 3 σ band with a 5-bar persistence test simply does not trade often enough to judge. The next step that would make it judgeable is more bars (the same document on 200,000 bars, or on several instruments), and the workflow only generates 5,000, so that is left as the obvious next run rather than faked here.

**Honest limitations.**

- The sample catalog is a synthetic random walk with a slight upward drift (+0.002 × (rand - 0.48) per bar), not a real market, so a long-only fade inherits that drift.
- Cash account, one venue, fixed size, no funding, no slippage model beyond the venue's `ohlcPath` fill.
- The VWAP resets at the session boundary, so the first bars of each day have a band that is still filling; the `ready` guard covers the deviation window but not the early-session VWAP.
- Two round trips cannot separate this design from luck in either direction.

**Reproduce.**

```
dotnet run --project examples/Bytex.Examples --configuration Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli --configuration Release -- documents validate --document examples/community/simsue-labs-vwap-band-fade/strategy.json
dotnet run --project src/Bytex.Cli --configuration Release -- backtest --config examples/community/simsue-labs-vwap-band-fade/backtest.json --output ./reports
```
