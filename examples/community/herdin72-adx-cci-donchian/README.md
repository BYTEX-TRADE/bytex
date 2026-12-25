# ADX/CCI-confirmed Donchian breakout

Original community strategy for the Bytex DoraHacks hackathon. AI-assisted; every figure below is from an actual local run on 25 Dec 2026 at engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

## Idea

A plain Donchian breakout fires in chop as readily as in a trend. This strategy only buys a close above the prior 30-bar Donchian upper band when trend strength and momentum agree, and refuses entries that are already extremely stretched:

- close crosses above Donchian(30, excludeCurrent) upper;
- ADX(14) >= 20 and +DI > -DI;
- CCI(20) < 180;
- long only, one position at a time (`onlyWhenFlat`).

Market/timeframe in the submitted document: `SIM/BTCUSDT`, 1-minute bars. The same document can be pointed at a real BTCUSDT catalog; the evidence run uses the repository's generated sample catalog, so it proves the document validates, trades and respects its risk rules end to end. It is **not** evidence of live profitability — the sample series trends strongly and the headline return is a property of that synthetic data.

## Risk rules

- Sizing: risk-percent mode, 1% risk per trade (document parameter `riskPct`).
- Stop: below the Donchian lower band, offset by 1.25 x ATR(14).
- Target: 2.5R. Trail to breakeven after 1R.
- Time stop: 180 bars.

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/herdin72-adx-cci-donchian/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/herdin72-adx-cci-donchian/backtest.json --output ./reports
```

Validation result: `valid (0 warnings)`.

## Backtest result (generated sample data)

Config: `backtest.json` — SIM cash account, starting balances 1,000,000 USDT + 10 BTC, 20,000 one-minute bars, 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z. Full engine output in `result.json`.

- Orders: 244; positions: 64 (64 closed, 0 open)
- Win rate: 65.6% (42 winners, 22 losers)
- USDT: 1,000,000.00 -> 1,217,062.21, PnL +217,062.21 (+21.71%), fees 141,886.57
- Max drawdown: 48,773.39 (3.93%); profit factor 2.43; Sharpe 11.14

Again: synthetic trending sample data. The checkable claims are reproducibility, order/position counts, final balance and drawdown from `result.json`, not a live-market edge.
