# VWAP band reclaim with a trend gate (NodeFox)

A long-only mean-reversion strategy document (JSON, schema 2.0) for BTCUSDT 15-minute bars. It buys capitulation only inside an uptrend, and otherwise sits in cash.

## Idea

Most "buy the dip" rules lose in a falling market because every dip is followed by a lower one, and fees finish the job. This document therefore stacks three independent conditions before it risks anything:

1. **Statistical stretch + reclaim** — close crosses back above the lower daily VWAP band at −2.5σ (`level.vwapBands`, deviation window 96 bars). Entry is the reclaim, not the fall.
2. **Washed-out momentum** — RSI(14) below 50 at entry, so the bounce has not already happened.
3. **Trend gate** — close above EMA(200). This is the condition that matters most: in the test window below BTC fell about 44%, and without the gate the same rules lost 9.65% over 141 positions; with it, the strategy took 14 positions and stayed near flat.

Risk rules: position sized by risk (0.25% of balance to the stop, capped at 25% of balance notional), stop 1 ATR below the lower band, target 2R, stop trails to breakeven after 1R, time stop 96 bars (24h), and a 32-bar cooldown after a losing close.

## Backtest reported here

- Market/data: BTCUSDT 15m bars, 2026-09-25 02:00 UTC to 2026-12-24 01:45 UTC (8,640 bars), fetched from the public Binance klines mirror (`data-api.binance.vision`, `/api/v3/klines?symbol=BTCUSDT&interval=15m`), imported into a local catalog as `bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider`. CSV SHA-256: `5b1ac336529d4dd6e1be0d15422cf042c10e9987e4ef2ab1218f0cd6988fa59d`. Raw data is not redistributed in this PR; the fetch is reproducible from the public endpoint.
- Starting balance 10,000 USDT, simulated venue, engine fees/slippage as configured by the SIM instrument.
- Result (`result.json`): 42 orders, 14 positions (13 closed, 1 open), win rate 53.8%, PnL **+36.97 USDT (+0.37%)**, fees 67.82 USDT, max drawdown 64.53 USDT (0.64%), profit factor 1.42, Sharpe 0.85. Buy-and-hold over the same window was about −44%, so the honest claim is capital preservation with a small positive expectancy, not outperformance in a bull market.
- Parameter honesty: `bandK`, `rsiCap`, and `cooldownBars` were selected from a small 12-combination sweep on this same window, so the figures are in-sample and should be read as "the rules execute and behave as described", not as a promise. Neighbouring settings (bandK 2.5 / RSI 50 / cooldown 96) were also positive (+0.25%, PF 1.30); wider RSI caps were not.

## Reproduce

From the repository root, with the catalog prepared as above at `./catalog`:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/songxiaoxu3m-cmd-vwap-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/songxiaoxu3m-cmd-vwap-reclaim/backtest.json --output ./reports
```

Validation reported: `valid (0 warnings)` with catalog checks. The backtest writes `reports/songxiaoxu3m-cmd-vwap-reclaim/result.json`; compare orders/positions/PnL/fees/drawdown against the figures above.

## AI disclosure

This strategy document and README were drafted with AI assistance (Muse, on behalf of the account owner) and then validated and backtested locally by running the engine; the reported figures are from that actual run, not estimates.
