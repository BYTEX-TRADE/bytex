# Fibonacci 38.2–61.8 retracement continuation

Buy the first bar that takes out the previous bar's high while price sits in the 38.2–61.8 %
retracement band of the last confirmed swing and above its long EMA. The pullback has already given
back a third to two thirds of the last leg, the failed lower high says it stopped, and the trade is paid
by the same structure it was read from.

- **Market**: `SIM` BTCUSDT, 1-minute bars from the engine's sample catalog (`write-sample-catalog 5000`).
- **Structure**: `level.swing` (strength 5) gives the last confirmed pivot high and low; `level.fib` with
  `direction: up` turns that pair into the retracement levels.
- **Zone**: `cond.inBand` on the close between `r618` and `r382` — price has retraced at least 38.2 % and
  no more than 61.8 % of the swing leg.
- **Trend**: the close is above `EMA(trendPeriod)` = EMA(200).
- **Confirmation**: `level.prevBar` and a `cond.compare` on the close above the previous bar's high —
  the pullback stopped making lower highs.
- **Stand aside**: `risk.cooldown` false for `cooldownBars` (60) after any closed trade, so the rule
  cannot re-enter the same zone bar after bar.
- **Exit**: stop `stopAtr` × ATR(14) under the fill; target is a **level**, the `swing:high` the
  retracement was measured from; `timeStopBars` (120) closes a trade that stops moving.
- **Sizing**: fixed `size` BTC per trade, one position at a time.

## The idea

A retracement is only interesting if the thing being retraced is still there. The swing high and low are
the market's own record of the last leg, so the 38.2–61.8 % band is a place where a continuation has
historically been paid to bet on rather than a level anyone drew by hand.

Two rules make that usable instead of decorative. First, the band is entered only on a bar that takes out
the previous high: in a pullback the bars are making lower highs, so a close above the last one is the
first evidence that the retracement is over, and it costs a bar of the move to see it. Second, the target
is the swing high instead of a fixed multiple of risk, so the payoff is whatever the structure is worth —
on a shallow swing that is less than 1 R, and the run below shows what that does when the win rate is
around 30 %.

The cooldown is there because the zone is a *place*, not an event. Without it the rule fires again on
the next bar that qualifies, and on a 1-minute series that is a way to pay commission repeatedly for
the same opinion.

## Reproduce it

From the repository root:

```
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-fib-retrace/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-fib-retrace/backtest.json --output ./reports
```

The run that produced `result.json` here is
[this workflow run](https://github.com/simsue-labs/ext-f-audit/actions/runs/49402796535), on
`simsue-labs/bytex` at the commit this pull request is based on, catalog from the engine's own
`write-sample-catalog ./catalog 5000` (5,000 bars, default seed).

`documents validate` answers:

```
Fibonacci 38.2-61.8 retracement continuation: valid (0 warnings)
```

## The figures

From `result.json` (USDT account, 1,000,000 USDT + 10 BTC starting balances, `ohlcPath` fills, SIM venue):

```
Orders:      111   Positions: 37 (closed 37, open 0)
Win rate:    29.7 %   Winners: 11   Losers: 26   Avg duration: 00:13:04
[USDT] start 1,000,000.00  end 999,851.71  pnl -148.29  fees 198.30  max drawdown 158.76
```

The same document with `cooldownBars` set to 0 — every qualifying bar allowed to enter — is
[this run](https://github.com/simsue-labs/ext-f-audit/actions/runs/49402384151):

```
Orders:      234   Positions: 78 (closed 78, open 0)
Win rate:    29.5 %   Winners: 23   Losers: 55
[USDT] pnl -384.18  fees 416.44  max drawdown 388.18
```

Both rows are the same rule on the same catalog; the only difference is the cooldown. Standing aside for
60 bars after a closed trade more than halved both the trade count (78 → 37) and the commission bill
(416.44 → 198.30), and more than halved the loss.

## What this shows, and what it does not

It shows the document is valid, that `level.fib` levels, `cond.inBand`, `level.prevBar` and
`risk.cooldown` compose into one complete rule, and that the risk node covered every position: 37 round
trips, no open position at the end, no faulted strategy.

It does **not** show an edge:

- **Gross of commissions both runs are positive** (+32 USDT without the cooldown, +50 with it) and net
  of them both lose. At ~13 minutes per trade on a 1-minute series the rule is fighting the cost of
  being right 30 % of the time with a structure-sized target — the cooldown comparison is the honest
  version of that lesson, not a footnote to it.
- A 30 % win rate with a target that is often below 1 R is a losing shape even before fees; the target
  being the swing high is what makes that arithmetic, and a fixed 2 R target would be a different
  experiment (and a different strategy).
- The data is 5,000 generated bars, not a market; one sample, one seed, and the cooldown, the band and
  the stop were all picked while looking at these runs.

What would make it real: archived exchange bars over months, a walk-forward across the band
(`r382`/`r618`), `cooldownBars` and the stop multiple, and a fee model of the venue it would actually
trade — the two runs above already say that the fee model is the variable that decides whether this rule
is worth anything.
