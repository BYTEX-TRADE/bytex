# Does a premium threshold help a quarterly spot–futures pair?

This C# backtest asks whether waiting for a 1.5% premium improves a matched BTC spot purchase and quarterly futures sale. Both orders use the same base quantity. The trade earns money if the futures premium in USDT narrows enough to pay for both entries and both exits. It has no perpetual leg and earns no funding. ETH is a separate transfer check.

**Finding.** In the later BTC sample the screen cut four-leg trades from 11 to 6 and reduced fees, but also cut net profit from 201.18 to 158.57 USDT. The filtered strategy did not improve maximum daily drawdown. The evidence does not support claiming that the threshold adds value.

## Decision rules

- Observe completed UTC daily bars for spot and one dated contract at a time. Use the final 84 days before the Friday of delivery through two days before it. The trading windows never overlap. The data timestamp is the following midnight. Pair only identical timestamps. Ignore revisions and duplicates.
- Between 84 and 28 days before delivery Friday, inclusive, take the first close with at least 100 base units of daily futures volume and a futures/spot ratio of at least 1.015. There is at most one attempt per quarter.
- Divide 2,000 USDT by the signal's spot close and round down to 0.001 units. At the next daily close reduce **both** legs to fit 95% of the free balance in each account. Enter long spot and short one linear contract per base unit. A mismatch observed on a later synchronized close or a missing day requests a flatten. These are separate simulated orders, with no guarantee of simultaneous fills.
- Liquidate at 00:00 UTC three calendar days before delivery Friday. Exit earlier at the next close if spot has risen at least 50% from the entry close or the futures/spot ratio has widened by at least 0.05. Do not re-enter. There is no modeled delivery or settlement fill.

The [protocol](protocol.md) records a sizing correction. In the first development run, two 2023 spot buys were denied after earlier losses in the spot account. The futures gains were in another account. The correction uses the smaller of the two accounts' available quantities without transferring funds. All results below use this rule. The later BTC result was unchanged.

## What the engine measured

Each simulation starts with 3,000 USDT on the SPOT cash venue and 7,000 USDT on the DATED margin venue. These are two local accounts modeling Binance data. The future uses 1× leverage, 100% initial and 5% maintenance margin. Fixed settings include 0.001 size steps, 5 USDT minimum notional, 0.01 price ticks except 0.1 on the BTC future, one adverse tick per fill, OHLC bar path, 1% volume participation and seed 42. The base fee is 10 bp per fill on each leg. Cash pays no interest.

| Asset and calendar | Complete pairs | Final USDT | Net cumulative return | Daily maximum drawdown |
|---|---:|---:|---:|---:|
| BTC Apr 2021 – Dec 2023 | 5 | 10,271.63 | 2.72% | 0.96% |
| BTC Jan 2024 – Sep 2026 | 6 | 10,158.57 | 1.59% | 0.72% |
| Same BTC period at 20 bp | 6 | 10,108.15 | 1.08% | 0.82% |
| Same BTC period without the premium screen | 11 | 10,201.18 | 2.01% | 0.72% |
| ETH Apr 2021 – Dec 2023 | 5 | 10,224.05 | 2.24% | 0.91% |
| ETH Jan 2024 – Sep 2026 | 6 | 10,187.13 | 1.87% | 0.65% |

### Auditing the saved report

In the later BTC test, 24 fills closed 12 individual positions. Group the positions by contract quarter to get six paired trades. Four pairs were profitable. A win rate on individual legs answers a different question. Spot ended at 4,280.75444734 USDT and futures at 5,877.81078010 USDT, for 10,158.56522744 USDT combined after 50.41863256 USDT of commissions. Those commissions are already included.

| Contract | Entry UTC | Exit UTC | BTC each side | Combined net USDT |
|---|---|---|---:|---:|
| Mar 2024 | Jan 6 | Mar 6 | 0.045 | −11.18 |
| Jun 2024 | Apr 6 | Jun 25 | 0.029 | 82.49 |
| Sep 2024 | Jul 6 | Sep 24 | 0.035 | 34.48 |
| Dec 2024 | Oct 5 | Nov 22 | 0.032 | −28.84 |
| Mar 2025 | Jan 4 | Mar 25 | 0.020 | 55.26 |
| Dec 2025 | Oct 4 | Dec 23 | 0.016 | 26.35 |

The first pair shows why a premium is not locked profit here. The futures sale and spot purchase differed by 1,300.88 USDT per BTC, but closing the two legs on the early exit cost a spread of 1,330.90 USDT per BTC plus commissions. With 0.045 BTC per leg this pair lost 11.18 USDT after fees.

### Limits

Six trades are a small sample, and the screen opened no BTC pair in 2026. Dropping one quarter at a time and recomputing later sizes gives returns of 0.76% to 1.87% at 10 bp and 0.33% to 1.47% at 20 bp. The independent model returns 1.47% with a two-day entry delay and 0.58% at 30 bp per fill. The BTC and ETH tests share calendar conditions. These are historical diagnostics, not forecasts. The simulator uses closing marks and fixed fees. Intraday margin calls, separate fills, changing exchange rules, outages and queue depth can materially change outcomes. This example is for historical replay only.

## Reproduce

Use the repository root at BYTEX Engine 1.0.1 commit `0cc833d` with .NET 10 and Python 3.10+. The [public Binance archives](https://github.com/binance/binance-public-data) supply individual USD-M futures daily bars from monthly ZIPs. Spot uses Binance's public klines endpoint. Contracts follow the [quarterly specification](https://www.binance.com/en/support/faq/detail/3ae441db4ae740e19af3fe9228eb6619). The model sets activation to the start of the observed contract window. No credentials are used.

The input manifest pins normalized CSVs for two spot histories and 44 distinct futures. Columns are close date, open, high, low, close and base volume. Download with the included script. Use fresh catalog paths on the first build and reuse them thereafter.

```sh
set -eu
ex=examples/community/astrorehan-quarterly-basis
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex" -c Release -m:1 -warnaserror
python3 "$ex/fetch.py"
for bp in 10 20; do
  dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj" "$ex/obj/cat$bp" "$bp"
done
python3 "$ex/run.py"
python3 "$ex/verify.py"
python3 "$ex/study.py"
```

To rerun only the saved BTC configuration after setup:

```sh
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" backtest --config "$ex/backtest.json" --output "$ex/obj/test"
```

The verifier independently reconstructs the two legs from the CSVs, checks exact fill quantities, directions, dates and prices, and reconciles both account balances and every invested daily mark to one cent. It also requires all orders filled, no remaining positions, no liquidations or funding entries, and no strategy faults. A repeat and a reverse-feed replay must reproduce the saved report apart from the run ID and wall-clock metadata.
