# Ichimoku cloud breakout with ADX trend filter

A long-only trend strategy for BTC/USDT that combines three classic, widely
followed signals instead of relying on a single crossover:

1. **Tenkan/Kijun bullish cross** (Ichimoku 9/26/52) — short-term momentum
   turns up through the base line.
2. **Price above the cloud** — the close must be above the top of the
   Ichimoku cloud (Senkou span A/B as it applies to the current bar), so the
   cross happens in bullish territory rather than inside the cloud.
3. **ADX trend filter** — ADX(14) must be at least 25, so entries only fire
   when the market is actually trending and are skipped in sideways chop,
   where TK crosses whipsaw.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, long only)
- Bars: 1-minute, last price (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- The same document can be retargeted to a live venue by changing the
  instrument ref; parameters below are the shipped defaults.

## Entry and exit rules

- **Entry**: market buy when all three conditions above are true on a bar
  close and the strategy is flat. One position at a time.
- **Position sizing**: risk-percent sizing, 0.5% of balance at risk to the
  stop, capped at 25% of the free quote balance.
- **Stop**: below the Kijun line, buffered by 2× ATR(14), so the stop sits
  under trend support rather than at a fixed distance from entry.
- **Target**: 2R. **Trail**: stop moves to breakeven after +1R.
- No time stop; the position exits on stop, target, or the trailing stop.

Parameters (`conversion`, `base`, `spanB`, `adxMin`, `stopBufferAtr`,
`riskPct`) are declared in `strategy.json` and can be swept or overridden
from the backtest configuration.

## Backtest

Data is the repository's deterministic synthetic catalog, so anyone can
reproduce the exact figures without downloading market data:

- Generator: `examples/Bytex.Examples` `write-sample-catalog`, 20,000
  one-minute bars, seed 7, start price 50,000 USDT
  (`TestData.RandomWalkBars`), period 2025-01-01T00:01Z to
  2025-01-14T21:20Z.
- Starting balances: 1,000,000 USDT and 10 BTC; simulated venue, cash
  account, instrument fees 0.1% maker/taker.
- Engine commit: `9a6856b11a0cf7aad80eb03e0866953200437563`.

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/le-muse-6778-ichimoku-cloud-breakout/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/le-muse-6778-ichimoku-cloud-breakout/backtest.json \
  --output ./reports
```

`strategy.json` validates with 0 warnings. The run writes
`reports/ichimoku-cloud-breakout/result.json`; the submitted `result.json`
in this directory is that file.

### Reported figures (USDT)

| Metric | Value |
| --- | --- |
| Orders | 72 |
| Positions (closed) | 24 (24) |
| Win rate | 50.0% (12 winners / 12 losers) |
| Ending balance | 1,008,047.76 USDT |
| Realized P&L | +8,047.76 USDT (+0.80%) |
| Fees | 12,053.61 USDT |
| Max drawdown | 6,220.78 USDT (0.62%) |
| Profit factor | 1.62 |
| Expectancy | +335.32 USDT per position |

Note the fees are larger than the net profit: on 1-minute bars with 0.1%
taker fees, turnover is the dominant cost, which is exactly why the ADX
filter and the 2×ATR stop buffer matter — tighter stops and unfiltered
crosses churned the account in testing. This is synthetic random-walk data
with a slight upward drift; it demonstrates the document runs and the risk
rules behave, and is not evidence of live profitability.

## AI disclosure

This strategy document and README were drafted with AI assistance, then
built, validated and backtested locally by the submitter; the figures above
are from that local run.
