# Squeeze release with trend gate

Long-only BTCUSDT strategy document (Engine strategy document format v2), evaluated on 1-minute bar closes. It is built around one idea: volatility compression on its own is not a trade, and a band breakout on its own is often just noise. The entry needs both, in sequence, plus a trend gate.

## How it works

1. **Arm on compression.** Bollinger Bands (20, 2.0) width is converted to a 100-bar z-score. When that z-score falls below -0.75, a latch arms the setup and stays armed until a position opens.
2. **Release.** Entry triggers when the close crosses above the Keltner Channel upper band (EMA 20, 1.5 x ATR14).
3. **Trend gate.** At the release bar, price must also be above the 100-bar EMA and +DI must lead -DI (ADX 14), so releases against the prevailing direction are skipped.
4. **Momentum window.** RSI(14) must sit between 50 and 68: rising, but not already stretched.
5. **Risk gates.** After a losing close the strategy waits 32 bars before entering again, and entries stop for the UTC day once realised losses reach 500 USDT.

## Position sizing and exits

- Size is risk based: 0.5% of balance at risk to the stop, capped at 25% of balance notional.
- Stop sits 0.5 ATR below the Keltner middle line at entry.
- Target is 2.5R. After 1.25R the stop trails to breakeven.
- A 192-bar time stop closes a position that goes nowhere.
- One position at a time (`onlyWhenFlat`), market entry on the signal bar close.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `squeezeZ` | -0.75 | Width z-score that arms the latch |
| `trendPeriod` | 100 | Trend EMA length in bars |
| `riskPct` | 0.5 | Percent of balance risked per trade |
| `dailyLossLimit` | 500 | Daily realised loss limit in USDT |

## Reproduce

From the repository root, with the sample catalog the examples project writes (synthetic SIM BTCUSDT 1-minute bars, 5000 bars):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/messbiily273-jpg-squeeze-release/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/messbiily273-jpg-squeeze-release/backtest.json --output ./reports
```

The backtest starts from 100,000 USDT on the SIM cash venue and writes `reports/messbiily273-jpg-squeeze-release/result.json`. All figures are in USDT. Note: I could not run the .NET engine in my current environment, so no result.json is included in this PR yet; the commands above reproduce it, and I will add the engine output before the hackathon deadline.

To run it on archived market data instead, import bars into a catalog, point `catalogPath` and the candle series at that catalog, and retarget the instrument `marketKey` in `strategy.json` to the venue and symbol imported.
