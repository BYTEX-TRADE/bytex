# Liquidity Sweep + IFVG (C#)

An original session-based reversal strategy by winwinya, ported faithfully
from the author's own XAUUSD MetaTrader model ("EA Family") to a compiled
Bytex C# strategy. The JSON document format cannot express fair-value-gap
inversion, a frozen session range, or the short side, so this entry is C#.

## The idea

Once per UTC day:

1. **Asia session bias (00:00-03:00 UTC).** The Asia range high/low is frozen
   at 03:00. If Asia closed above its open, the bias is to fade strength and
   look for a SELL; if it closed below, look for a BUY. A minimum Asia range
   (default 5 bps) filters out flat sessions with no real bias.
2. **Liquidity sweep (entry window 03:00-06:00 UTC).** An M15 candle must
   penetrate the Asia high (for a sell setup) or Asia low (for a buy setup)
   and close back inside the range — a stop hunt that gets rejected.
3. **IFVG entry.** After the sweep candle closes, the first M3 fair value gap
   in the sweep direction must form, and then be inverted by an M3 close
   through its far edge, within 20 M3 bars and inside the entry window. That
   close triggers a market entry against the sweep.
4. **Risk.** Stop beyond the sweep extreme, target 2R (1:2 risk:reward),
   breakeven at 1R, maximum one trade per day, 5% daily-loss halt, 1% risk
   sizing with position notional capped at 25% of equity.

M3 and M15 bars are aggregated internally from the subscribed 1-minute
series, so the strategy runs on the standard sample catalog.

## Adaptations from the MT5 original

- Session hours are UTC parameters (`asiaStartHour`, `asiaEndHour`,
  `windowEndHour`) instead of broker time; BTC trades 24/7, so the Asia
  window is a clock convention, not an exchange session.
- Pip thresholds became basis points of price (`minSweepBps`, `minFvgBps`),
  which is instrument-agnostic.
- **`minStopDistanceBps` (default 30) is new and important.** In an
  independent Python backtest of this exact model on Binance BTCUSDT 3m data
  (Jul-Nov 2026, 49 trades), gross performance was roughly flat (-1.19R) but
  net was -46.41R after 0.10%/side taker fees, because the median stop
  distance was only ~$230 and the fee round trip cost ~0.9R per trade.
  **BTC spot taker fees hurt this model badly.** The minimum-stop filter
  refuses entries where fees would dominate the R; it does not create an
  edge, it only avoids the worst fee drag. On gold (the original instrument,
  approximated with GC=F 5m futures, 15 trades) the same model was +0.33R
  net — a sample far too small to conclude anything.
- Two deliberate bug fixes versus the original EA: setups expire at the
  window end (the original could enter hours late), and only the first
  valid FVG formed after the sweep candle close is used.
- The short side needs either a margin/perp venue or a base-asset balance
  on a cash venue (the sample config starts with 10 BTC for this reason).

Honest status: there is no proven edge here yet. This submission is a
faithful, runnable implementation of a real trader's model with its costs
documented, not a claim of profitability.

## Files

| File | Purpose |
| --- | --- |
| `LiquiditySweepIfvg.cs` | Strategy source (state machine, aggregation, bracket orders, breakeven) |
| `LiquiditySweepIfvgPlugin.cs` | Plugin registration for `--plugins` loading |
| `Winwinya.LiquiditySweepIfvg.csproj` | Project; references `src/Bytex.Core` from `examples/community/<name>/` |
| `backtest.json` | Runnable backtest config against the sample catalog |
| `result.json` | Engine result from the config below |

## Reproduce

From the Bytex repository root, with this folder at
`examples/community/winwinya-liquidity-sweep-ifvg-csharp/`:

```sh
dotnet build examples/community/winwinya-liquidity-sweep-ifvg-csharp/Winwinya.LiquiditySweepIfvg.csproj \
  -c Release -o ./plugins/winwinya-liquidity-sweep-ifvg
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/winwinya-liquidity-sweep-ifvg-csharp/backtest.json \
  --output ./reports
```

Data: the repository sample catalog, `SIM/BTCUSDT` 1-minute bars,
2025-01-01T00:01Z to 2025-01-04T11:20Z (5,000 bars), starting balances
1,000,000 USDT + 10 BTC, cash venue, `ohlcPath` bar execution.

## Result (sample catalog)

The 3.5-day sample produced **0 orders**: on 2025-01-02 and 2025-01-03 the
full setup sequence fired (Asia bias up, sweep of the Asia high at 03:00 UTC,
bullish FVG, inversion), but both entries were refused by the
`minStopDistanceBps` filter (stop distances 24.7 bps and 22.6 bps vs the
30 bps minimum). Final balances unchanged: 1,000,000 USDT, 10 BTC,
max drawdown 0. That is the filter doing its job on a tiny sample, and it
is reported as-is rather than tuned away. Set `minStopDistanceBps` to 0 in
`backtest.json` to see the unfiltered entries — and the fee drag described
above.
