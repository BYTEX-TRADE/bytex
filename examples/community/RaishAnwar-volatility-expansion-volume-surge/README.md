# Volatility expansion + volume surge breakout (BTCUSDT 4h)

## Idea
Most breakouts fail because nothing changed: same volatility, same participation.
This strategy only buys a 10-bar high breakout when the regime itself is expanding —
short-term ATR(14) above 1.3× long-term ATR(60) — **and** volume is surging
(z-score of volume over 20 bars > 1), with price above EMA(100) so it never fights
the larger trend. It trades rarely by design.

## Rules
- Market/timeframe: BTCUSDT, 4-hour bars, long only, one position.
- Entry (bar close): close crosses above prior 10-bar high AND ATR(14)/ATR(60) > 1.3
  AND volume z-score(20) > 1 AND close > EMA(100).
- Stop: entry − 2×ATR(14). Target: 4R. Breakeven trail after 1R. Time stop 75 bars.
- Sizing: risk 0.75% of balance per trade, notional capped at 20% of balance.
- Cooldown: 6 bars after a losing close. Max 1 open position.

## Engine result (result.json in this directory)
Run on BYTEX Engine commit 1aa9c57 (Release 1.0.1), Binance BTCUSDT 4h bars
2023-01-01 → 2026-12-01 (8,581 bars), 100,000 USDT start, 0.1% maker/taker
fees. Final account value **106,429.66 USDT (+6.43%)**, profit factor
**2.53**, max drawdown **2,559.25 USDT (2.41%)**, fees 507.63 USDT,
43 orders / 26 fills, 13 closed positions,
win rate 46.2%, Sharpe 0.60. Target 4R was chosen from an
engine sweep (2.5R/3R/3.5R/4R/5R all profitable; middle value kept, not the
maximum). The engine figures below are the authoritative ones.

## Evidence (independent Python replication, before engine run)
Data: Binance public BTCUSDT 4h klines via data-api.binance.vision,
2023-01-01 → 2026-12-01 (8,581 bars). Fees 0.1% per side, stop-first intrabar
fills, $100,000 start. The Python replication uses different fill assumptions from the engine, so
its figures differ from result.json above; both are reported honestly.

| Window | Trades | Win rate | PnL (USDT) |
|---|---|---|---|
| 2023–2024 | 16 | 56.2% | +10,008 |
| 2025–2026 (out-of-sample) | 10 | 60.0% | +4,698 |
| Full | 26 | 57.7% | +14,706 (+14.7%), max drawdown 1.95%, profit factor 5.08 |

Cross-market check, same rules/parameters: ETH +7.4% (PF 2.00), SOL +5.2%
(PF 1.54), BNB +4.0% (PF 1.32); out-of-sample 2025–26 positive on all four.
Parameter neighbourhood (ATR ratio 1.2/1.4, volume z 0.7/1.3, EMA 50/200,
lookback 8/14) stays profitable in both windows — no single magic parameter.
Fee stress at 0.2%/side: +13.6%, PF 4.37. Honest caveat: only 26 BTC trades,
so the profit factor is flattered by a small sample; treat the edge as
"selective and robust across markets", not as a promised return.

## Reproduce (engine)
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/RaishAnwar-volatility-expansion-volume-surge/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/RaishAnwar-volatility-expansion-volume-surge/backtest.json --output ./reports
```
Catalog: Binance BTCUSDT 4h klines from data-api.binance.vision
(2023-01-01 → 2026-12-01, 8,581 bars) exported to CSV
(timestamp,open,high,low,close,volume; unix_ms), sha256
09e35daa194f441dd92978d507dac56782d8688df844cac484dccc8e9dc602cc, then:
```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file BTCUSDT-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
```
Instrument definition: CurrencyPair BTC/USDT, price increment 0.01,
size increment 0.00001, maker/taker fee 0.001 (fetch-instruments returned
HTTP 451 from my location, so the definition was added from JSON).

AI disclosure: AI tools helped draft the document and the Python replication;
all numbers above are real output from that replication on the stated data.
