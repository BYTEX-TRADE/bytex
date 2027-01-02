# Underwater

**Not run yet.** This version holds the rule, the controls and the pass marks.

People hate to sell at a loss. So when a coin trades below what most holders paid, every rise meets sellers who finally get out even. When
it trades above, that wall is gone. Grinblatt and Han (2005) found this in shares. This rule holds a coin only while its crowd is in
profit.

Nobody publishes what holders paid. But if twice the usual number of coins changes hands today, about twice the usual number of people now
own it at today's price. That is enough to keep an estimate.

## Rule

For each coin keep one number, the average price paid. Every day:

1. Coins traded today, divided by coins traded in the last 100 days, is the part of holders that is new. It is never above one.
2. Move the average towards today's typical price, (high + low + close) / 3, by that part.

Once a week, at the daily close: the price is above the average, hold the coin with one twelfth of the account. Below it, that twelfth
stays in dollars.

The 100 days are an assumption. Nobody knows how fast holders are really replaced, coins moved off the exchange are not seen, and some
volume is the same coins going round.

## Test, fixed before the first run

Binance spot, daily candles. The coins are the twelve with the most USDT volume in the 92 days before 1 January 2020
(`evidence/ranking-2020-01-01.csv`, made with the tool of our entry #7582), so no later winner was picked. Binance renamed EOS to A and
MATIC to POL and swapped them one for one, and their candles go on under the new name. 2020 only fills the history.

The test runs from 1 January 2021 to 30 November 2026: 100,000 USDT, no loan, 0.15 % per fill (0.1 % fee and 0.05 % slippage). The rule
sees finished days only and its orders fill at the next daily open. Sales go first, and purchases that need their money follow one
day later. Changes below 2 % of the account are left out.

| Run | What it does |
| --- | --- |
| rule | holds each coin whose price is above what its holders paid |
| clock | the same, with an average that replaces one hundredth a day whatever the volume |
| losing | holds each coin whose price is below what its holders paid |
| everything | holds all twelve in equal parts, reset every week |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs.
2. It earns more than the average by time.
3. It earns more than the average by time in both halves.
4. It earns more than the coins with losing holders.
5. It has a better Sharpe than all twelve coins.
6. It has a smaller deepest fall than all twelve coins.
7. It is still ahead at double cost.

The control by time is the one to beat. It is a plain slow average of the same length. If the rule does not beat it, the volume adds
nothing and this is a moving average with a story.

## Results

Not run yet. The rules, the controls and the pass marks above were committed first.

## Nearest entries

Many entries use a moving average, and some a volume-weighted one over a session or a fixed window. I found none that lets volume decide
how fast old prices are forgotten, or that reads the result as the crowd's profit.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-underwater/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-underwater/strategy -c Release -o ./data/underwater/plugins
python examples/community/sireadell-underwater/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-clock.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-losing.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-everything.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/underwater/plugins backtest --config examples/community/sireadell-underwater/evidence/run-double-cost.json
python examples/community/sireadell-underwater/evidence/score.py
```

`prepare.py` downloads the monthly files, checks each against the SHA-256 Binance publishes, and checks the finished tables against
`evidence/data-sha256.txt`. The full scoring output is in `evidence/results.txt`.
