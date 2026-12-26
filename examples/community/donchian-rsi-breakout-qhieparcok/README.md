# Donchian 40 breakout with RSI 55-75 filter

Author: qhieparcok (GitHub) / qhieparcok (Discord)

## Idea

A long-only trend-following breakout. Price crossing above the upper Donchian 40 band signals a new 40-bar high; requiring RSI(14) to be between 55 and 75 keeps entries in confirmed momentum while avoiding entries when momentum is already stretched above 75.

## Rules

- Entry: close crosses above Donchian(40) upper band AND 55 <= RSI(14) <= 75. Market buy 0.01 BTCUSDT.
- Exit: close crosses below Donchian(20) lower band, OR RSI(14) falls below 45. Market sell 0.01 BTCUSDT.
- Instrument: SIM BTCUSDT, 1m bars.

## Backtest

Validation: the strategy document validated successfully before the run.

```bash
dotnet run --project src/Bytex.Host -- validate examples/community/donchian-rsi-breakout-qhieparcok/strategy.json
dotnet run --project src/Bytex.Host -- --config examples/community/donchian-rsi-breakout-qhieparcok/backtest.json
```

Config: synthetic bars, seed 7, 5,000 bars, starting cash 100,000, max position notional 50,000, max gross exposure 60,000 (see `backtest.json`).

Result from my local run: **-0.05% return** over the 5,000 synthetic bars. This is a small loss on synthetic data and is reported as-is; it is not a claim of profitability.

## Parameters

| Parameter | Value | Notes |
| --- | --- | --- |
| Donchian entry period | 40 | Breakout channel |
| Donchian exit period | 20 | Faster trailing exit channel |
| RSI period | 14 | Momentum filter |
| RSI entry range | 55-75 | Confirmed but not stretched momentum |
| RSI exit | below 45 | Momentum failure |
| Order quantity | 0.01 | Fixed size |

## Notes

- The RSI upper bound (75) is the main difference from a plain Donchian breakout: late, overextended breakouts are skipped.
- Synthetic data only; results will differ on real market data. No live-trading claim is made.
- AI assistance was used to prepare this submission; the document was validated and the backtest was run locally before submitting.
