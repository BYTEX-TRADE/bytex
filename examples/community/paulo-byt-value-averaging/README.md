# Value averaging for BTC (buy-only, JSON document)

Weekly buys sized to keep the holdings on a target growth path: it buys more after drops, less after pumps, and never more than a cap.

## The idea

Plain dollar-cost averaging (DCA) spends the same amount every week. Value averaging instead fixes how much the holdings *should be worth* by each week, and buys whatever closes the gap.

Week k's target is `k × 100 USDT`. Example with small numbers:

- Week 2's target is 200 USDT. Week 1 bought 100 USDT of BTC, and the price then rose 20%, so the holdings are worth 120. Week 2 buys **80**.
- Week 3's target is 300 USDT. Suppose the holdings are now worth 160 after a drop. Week 3 buys **140**.
- Tiny version: a target of $20 and holdings worth $6 after a drop means it buys **$14**.

So it buys more when BTC is cheap and less when it is expensive. If the holdings are already at or above the target, it buys nothing. This version never sells.

## The rules

| | |
|---|---|
| Market | BTCUSDT spot on Binance (`bx-market:v2/BINANCE/BTCUSDT`), daily candles |
| Period | 2022-01-01 00:00 UTC to 2025-12-31 23:59 UTC (1,461 daily candles) |
| Buy day | The first daily candle of the period (2022-01-01, a Saturday), then every 7th daily candle after it: 209 buy days. A buy is decided at the candle's close. |
| Entry | On each buy day k: amount = `k × 100 USDT − BTC held × close` |
| Sizing | Buy `amount / close` BTC with a market order |
| Cap | One buy never spends more than **300 USDT**; a larger amount buys exactly 300 USDT |
| Minimum | An amount below **5 USDT** (Binance's minimum order value for BTCUSDT) is skipped |
| Exit | None. Buy-only, never sells, no stop. |
| Leverage | None. Spot, cash account. |
| Starting balance | 30,000 USDT, 0 BTC. When the cash runs out, buys stop. The results say when that happens, if it does. |
| Fees and fills | The engine's defaults, recorded with the results |

**Parameters were fixed before the first run and not tuned.** They are in this file and in `strategy.json` (`everyBars` 7, `step` 100, `cap` 300, `minBuy` 5). They are not changed after seeing results.

### The benchmark

`benchmark/` holds the comparison: **plain DCA**, 100 USDT on exactly the same 209 buy days, with the same period, balance, fees and fills. It is in its own folder so it can be removed without touching the strategy.

## How the document does it

`strategy.json` is a version 2.0 strategy document. No C# is needed.

| Node | What it does |
|---|---|
| `flow.timer` (`everyBars` 7, fires on the first bar) | The buy-day pulse |
| `flow.counter` | Counts the pulses, which gives k |
| `ind.math` × step | The target, k × 100 |
| `risk.exposure` | The holdings value, BTC held × close. It reads 0 before the first buy, which `data.position` does not (it publishes nothing while flat). |
| `ind.math` (subtract, divide) | The amount in USDT, then the quantity in BTC |
| `cond.compare`, `cond.not`, `cond.all` | Routes each buy day to one of three outcomes: amount above the cap, amount between 5 USDT and the cap, or skip |
| `act.order` `buyCap` | Buys 300 USDT (sizing `notional` 300 with a 300 ceiling) |
| `act.order` `buyVar` | Buys the computed quantity through its `quantity` input |

Why two order nodes: a quantity wired into `act.order` replaces the node's sizing entirely, ceiling included. A document has no "minimum of two numbers" node, so the cap is a separate branch.

`documents validate` reports one warning, **`NO_EXIT`** (no stop-loss or exit rule). That is expected: this is a buy-only accumulation strategy and selling is not part of it.

## Results

To be filled in from the real runs.

## Reproduce

To be filled in with the exact commands used.
