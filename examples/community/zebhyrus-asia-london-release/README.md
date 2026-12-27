# Asia range, London release

A long-only JSON strategy document for BTCUSDT on hourly bars. The idea is a
session handoff: the Asia session (00:00 to 07:00 UTC) often builds a quiet
range, and the London open is when that range either releases or fails. This
strategy only buys the release, and only when the range was genuinely quiet.

## Rules

Entry, evaluated on the hourly close, all of these at once:

- The bar traded inside the London window, 07:00 to 11:00 UTC. Bytex time
  candles are close-stamped, so the session node is set to 07:01 to 11:00:
  the hourly bars it admits are the ones stamped 08:00, 09:00, 10:00 and
  11:00, which traded 07:00 to 11:00. The fetch script converts OKX
  open-stamped candles to close stamps for the same reason.
- The close crosses above the high of the previous 7 bars, which at the
  London open is the Asia session range (`level.range`, current bar excluded,
  so the breakout bar can actually cross it).
- Volatility was compressed: the z-score of ATR(14) over 100 bars is below
  -0.5. A breakout out of an already wild tape is a different trade.
- Trend filter: the close is above EMA(200), so long breakouts are only
  taken with the longer trend behind them.
- RSI(14) is below 70, and the close is less than 1.5 percent above the daily
  VWAP, so the strategy does not chase a move that already ran.

Exit and risk:

- Stop below the Asia range low with a 0.5 ATR buffer, target 2R, and a
  12-bar time stop closes a trade that goes nowhere. There is deliberately
  no breakeven trail: on hourly bars it mostly converts slow winners into
  fee-paying scratches.
- Position size risks 0.5 percent of the balance on the stop distance
  (`riskPercent` sizing), one position at a time.
- 24-bar cooldown after a losing close, and entries stop for the day after a
  1.5 percent realised daily loss.

Parameters (`rangeBars`, `atrZCap`, `rsiCap`, `vwapStretchPct`, `riskPct`)
are document parameters, so a sweep can vary them without editing the graph.
The defaults above are the ones backtested here; they were picked from the
session structure (7 Asia hours, London window), not fitted to this window.

## Data

OKX public BTC-USDT hourly candles, 2026-07-01T00:00Z to 2026-12-26T00:00Z,
confirmed bars only: 4,272 bars. The window is closed, so the fetch script
reproduces the same file:

```sh
python3 examples/community/zebhyrus-asia-london-release/fetch-data.py
# bars 4272 sha256 15e11ad8dd0b22e13fd4ae8181c9f37e8c80379a01e56b89f651dfd194931744
```

The bars are imported under the SIM BTCUSDT instrument (spot, 0.1 percent
maker and taker fees, price increment 0.01, size increment 0.00001) so the
run needs no venue account. `instrument.json` in this directory is that
definition. Starting balance is 100,000 USDT, bar execution is `ohlcPath`,
and fills pay the instrument taker fee. No slippage model beyond the bar path
is configured, which flatters market entries; treat the figures as a
reproducibility check, not a promise.

## Reproduce

From the repository root:

```sh
python3 examples/community/zebhyrus-asia-london-release/fetch-data.py
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/zebhyrus-asia-london-release/strategy.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/zebhyrus-asia-london-release/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file examples/community/zebhyrus-asia-london-release/btcusdt-1h-okx.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/zebhyrus-asia-london-release/backtest.json \
  --output ./reports
```

`result.json` in this directory is the Engine result of that run. Figures a
reviewer can check first: 7 closed positions from 26 orders, 3 winners and 4 losers, final balance 100,122.19 USDT from 100,000 USDT (+0.12 percent), fees 1,037.77 USDT, maximum drawdown 993.51 USDT (0.98 percent), profit factor 1.07. That is roughly breakeven after fees on a small sample, and it is reported as such.

## Honest limits

- Six months, one symbol, one direction. Seven trades is a small sample;
  the strategy is a session-structure hypothesis, not a proven edge.
- Hourly bars with `ohlcPath` execution cannot see intrabar order beyond the
  bar path, and there is no extra slippage or funding (spot).
- The Asia range is approximated by the previous 7 bars, which is exact only
  at the 07:00 bar; later in the window it is a rolling 7-bar range.
- AI tools were used to write this document and README. The backtest was run
  locally and the numbers above are from that run.
