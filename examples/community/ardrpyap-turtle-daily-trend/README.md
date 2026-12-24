# Turtle daily trend (multi-asset, frozen parameters)

Long-only daily trend system using published textbook parameters, identical
on every asset. Nothing here was fitted to the test data: the numbers are
the classic Turtle 55/20 Donchian system with a 200-day SMA regime switch
and a 2xATR stop.

## Rules

- **Regime / cash switch:** trade only while daily close > SMA200.
  Below it the strategy sits in cash (all of 2022 in the test window).
- **Entry:** daily close above the prior 55-day Donchian high
  (`ind.donchian` period 55, `excludeCurrent`), market order, only when flat.
- **Exit:** daily close below the prior 20-day Donchian low
  (`act.close` gated by `data.position:isLong`). No profit target
  (`risk.exit` target unit `none`) — winners run until the channel exit.
- **Protective stop:** 2xATR20 below entry (`risk.exit`, anchor entry).
- **Sizing:** risk 0.5% of balance per trade (`riskPercent`), capped at
  34% of balance per asset, so a three-asset basket cannot over-commit.
- **Basket:** the same document rebound per asset by changing
  `instruments[0].marketKey` (BTCUSDT / ETHUSDT / SOLUSDT). The shipped
  `strategy.json` + `backtest.json` + `result.json` are the BTC instance;
  the multi-asset numbers below come from three instances sharing one
  100,000 USDT cash account.

## Results (actual runs, 24 Dec 2026)

Data: Binance public daily klines (`data-api.binance.vision`), BTC/ETH
2020-01-01..2026-12-23 (2,549 bars), SOL 2020-08-11..2026-12-23
(2,326 bars), imported into a local catalog; fee 0.1% per side.
Warm-up consumes the first 200 bars, so trading effectively starts 2021.

Engine backtest, three instances, one account:

- 100,000 -> **180,656.37 USDT (+80.66%)**, 44 closed positions
  (21W/23L, win rate 47.7%), profit factor **6.29**, fees 922.53,
  max drawdown **18.98%**, Sharpe 0.69.

Engine backtest, BTC instance only (the shipped `result.json`):

- 100,000 -> **122,874.34 USDT (+22.87%)**, 18 closed (8W/10L),
  profit factor 5.25, fees 367.68, max drawdown 11.37%.

Independent Python re-implementation of the same rules (next-open fills,
0.1% fee per side) for walk-forward detail:

- Basket +99.47%, 42 trades, PF 7.44, maxDD 17.31%; fee doubled +98.30%.
- Year returns: 2021 +59.99%, 2022 0.00% (cash all year), 2023 +18.80%,
  2024 +4.34%, 2025 -0.76%, 2026 +1.36% (to 23 Dec).
- Per asset PnL: BTC +29,668 (16 trades), ETH +38,591 (13),
  SOL +31,206 (13) — every asset positive with identical parameters.
- Sensitivity, one parameter at a time at +/-20% (breakout 44/66,
  exit 16/24, SMA 160/240, stop 1.6/2.4 ATR): **8/8 runs positive**
  (+80%..+134%). The result is not a knife-edge parameter choice.
- Engine vs Python differ in fill timing and sizing base, hence
  +80.66% vs +99.47%; direction and trade count agree.

## Honest limits — read before trusting any of this

- **Asset selection bias is real.** BTC/ETH/SOL are known survivors
  chosen in 2026; SOL in particular is hindsight. A 2021 basket picked
  blind would likely have done worse.
- **Few trades.** 42-44 positions in six years; the profit factor is
  carried by a handful of large trend winners (average winner roughly
  7x average loser). One missing winner changes the picture.
- **Drawdown 17-19%** exceeds a 15% comfort gate, and 2025 was
  slightly negative. This is a slow trend system, not capital
  preservation; cash (0%) beat it in 2022 and 2025.
- The Donchian/Turtle family is well known and crowded in this
  hackathon; the contribution claimed here is only the frozen-parameter,
  multi-asset, bias-disclosed packaging — not a new signal.
- A symmetric long-short variant also tested positive, but choosing
  short exposure after watching BTC fall ~45% is hindsight fitting, so
  it is deliberately not submitted.

## Reproduce

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ardrpyap-turtle-daily-trend/strategy.json
# prepare a daily-bar catalog (public Binance klines, no API key), then:
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ardrpyap-turtle-daily-trend/backtest.json \
  --output ./reports
```

`documents validate` on the shipped document: valid, 0 warnings.
AI assistance was used to prepare this submission; all numbers above are
from actual engine/Python runs on the stated data, nothing estimated.
