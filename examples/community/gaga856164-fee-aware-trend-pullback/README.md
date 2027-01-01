# Fee-aware trend pullback

A long-only JSON strategy document for the BYTEX Engine (schema 2.0). The idea
is not another indicator combination: it is a **fee hurdle**. Many small
backtest edges die on round-trip costs, so this strategy refuses to enter
unless current volatility (ATR as a percentage of price) is large enough that
a normal move can plausibly cover fees and slippage, and it keeps turnover low
by only buying pullbacks inside an established uptrend.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (the engine's simulated venue, as in the shipped
  document examples), 1-minute bars from the synthetic sample catalog.
- The document is instrument-agnostic: retargeting is one edit of the
  `instruments` market key plus a matching catalog. The reported run uses the
  synthetic catalog so any reviewer can reproduce it without paid data; it is
  evidence the document runs deterministically, **not** a claim about live
  BTC profitability.

## Entry rules (all must hold on a bar close)

1. **Trend filter** — EMA(21) above EMA(55).
2. **Pullback, not chase** — close within 0.4% of the fast EMA.
3. **RSI recovering, not stretched** — RSI(14) between 45 and 65.
4. **Fee hurdle** — ATR(14) / price above 0.15%. Below that, expected
   movement is too small relative to round-trip taker fees, so no trade.

One position at a time (`onlyWhenFlat`), market order.

## Position sizing and risk rules

- Risk-percent sizing: 0.75% of balance risked to the stop, with a hard
  ceiling of 25% of balance notional (`maxPercentOfBalance`).
- Stop: 1×ATR below the slow EMA level (the same level is wired to the
  order's stop input so sizing and protection agree).
- Target: 2.5R. After +1R the stop trails to breakeven.
- Time stop: 240 bars. A pullback that has not worked within that window is
  closed rather than held on hope.

Parameter neighbourhood: the gates are deliberately round numbers. Moving the
fee hurdle between 0.10% and 0.20% mainly changes trade count (higher =
fewer, larger-volatility entries); the RSI band edges ±5 and pullback band
0.3–0.6% change entry timing, not the structure. The strategy does not depend
on a single tuned value.

## Reproduce

Engine commit: `3019939dab7045b6fc9102ba1a93f1e6407f760e` (2026-12-31).
.NET 10 SDK required (`global.json` pins 10.0.100, rollForward latestFeature).

```bash
# from the repository root, with this directory copied to
# examples/community/gaga856164-fee-aware-trend-pullback/
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/gaga856164-fee-aware-trend-pullback/strategy.json

dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/gaga856164-fee-aware-trend-pullback/backtest.json \
  --output ./reports
```

`backtest.json` mirrors the shipped `examples/configs/backtest-document.json`:
SIM cash account, 1,000,000 USDT + 10 BTC starting balances, 1-minute
BTCUSDT bars from `./catalog`, engine default fee/fill assumptions (no
overrides). The engine writes `reports/<run-id>/result.json`; that file,
copied here as `result.json`, is the evidence. Check fills, final account
value and maximum drawdown in it (currency: USDT) and confirm a rerun
reproduces the same figures.

## Reported figures (from `result.json`, synthetic catalog)

Run `fee-aware-trend-pullback-sample`, 5,000 one-minute bars
2025-01-01T00:01Z to 2025-01-04T11:20Z, starting 1,000,000 USDT + 10 BTC:

- Orders 127, positions 41 (all closed, all long), win rate 36.6% (15W/26L)
- Ending USDT balance 1,000,353.31, PnL +353.31 USDT (+0.04%)
- Total commissions 20,468.50 USDT — the fee drag this strategy is built
  around is real even at this turnover; gross edge barely clears it here
- Max drawdown 11,688.20 USDT (1.17%), Sharpe 0.21, profit factor 1.01
- A rerun reproduced every figure exactly (timestamps/elapsed aside)

Synthetic data, so this evidences deterministic execution and fee behaviour,
not live profitability.

## Disclosure

Written with AI assistance. Every reported number comes from an actual engine
run of the commands above; nothing is estimated or copied from another entry.
