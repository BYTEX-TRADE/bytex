# IFP execution sensitivity report

All five cases use the same 166-bar generated catalog (seed 20260317), unchanged IFP parameters, 100,000 USDT starting balance, 0.02% maker fee and 0.05% taker fee in the baseline. Each case was run with Bytex's `BacktestEngine`; report files are under `sensitivity-reports/<scenario>/ifp-sensitivity-<scenario>/`.

## Assumptions and results

| Scenario | Engine assumptions | Positions / fills | Net PnL (USDT) | Commissions (USDT) | Max drawdown (USDT) | Market entry fills | Short stop fill |
| --- | --- | ---: | ---: | ---: | ---: | --- | ---: |
| Baseline | Instrument fees; market slippage probability 0; stop fills at trigger | 2 / 4 | 975.41281779 | 4.55548221 | 1,019.89370325 | Buy 160.0; sell 550.0 | 795.5 |
| Market-entry slippage | Probability 1 of Bytex's adverse one-tick market slippage (0.1 price tick) | 2 / 4 | 973.77591384 | 4.55588616 | 1,020.30779610 | Buy 160.1; sell 549.9 | 795.5 |
| Higher taker fees | Custom maker 0.02%, taker 0.10%; market slippage 0; stop at trigger | 2 / 4 | 971.64785454 | 8.32044546 | 1,022.68090650 | Buy 160.0; sell 550.0 | 795.5 |
| Adverse stop | Probability 0 of stop filling at trigger, so Bytex fills one instrument tick worse; baseline fees and no entry slip | 2 / 4 | 974.99831064 | 4.55568936 | 1,020.30821040 | Buy 160.0; sell 550.0 | 795.6 |
| Combined conservative | One-tick market slippage, custom 0.02%/0.10% maker/taker fees, one-tick-worse stops | 2 / 4 | 969.59583234 | 8.32166766 | 1,023.50950650 | Buy 160.1; sell 549.9 | 795.6 |

All scenarios kept the same trade count: one long target and one short stop. The long target filled at 323.4 in each case. Stop fill prices above are the short exit; the long stop remained unfilled at 78.3. The higher fee model leaves maker fees at 0.02%, so the long limit target still pays the baseline maker rate.

## Does realized stop risk exceed 1%?

The short signal candle close was 550.0 and the planned stop was 795.5, so the strategy sized 4.143 units from a 245.5 price distance. It uses the instrument's stored 0.05% taker rate to estimate entry and stop fees. The realized short loss is compared below with 1% of the account equity available immediately before that short entry (after the long trade):

| Scenario | Equity before short (USDT) | 1% budget (USDT) | Realized short loss (USDT) | Over budget (USDT) |
| --- | ---: | ---: | ---: | ---: |
| Baseline | 101,995.30652104 | 1,019.95306521 | 1,019.89370325 | No; 0.05936196 under |
| Market-entry slippage | 101,994.08370994 | 1,019.94083710 | 1,020.30779610 | Yes; 0.36695900 over |
| Higher taker fees | 101,994.32876104 | 1,019.94328761 | 1,022.68090650 | Yes; 2.73761889 over |
| Adverse stop | 101,995.30652104 | 1,019.95306521 | 1,020.30821040 | Yes; 0.35514519 over |
| Combined conservative | 101,993.10533884 | 1,019.93105339 | 1,023.50950650 | Yes; 3.57845311 over |

These small excesses are the expected result of keeping the stop and quantity based on the signal-close plan while actual entry, stop fill or venue fees become more adverse. No strategy or sizing parameter was changed.

## Supported features and limitations

- `FillModel.ProbSlippage` is supported by the backtest engine. At probability 1, Bytex moves a market fill one instrument tick against the order. It does not model a spread, variable slippage or deeper order-book impact.
- `FeeSettings` custom mode is supported; these runs use maker 0.02% and taker 0.10%. IFP's `RiskSizer` still reads the instrument's stored taker fee (0.05%), so it cannot anticipate an override set only in the venue's simulation config.
- `FillModel.ProbFillOnStop` is supported by `SimulatedVenueConfig`. Setting it to 0 deterministically makes a triggered stop fill one instrument tick worse. The JSON `BacktestVenueConfig` currently hard-codes this probability to 1 and does not expose a JSON field for it, so this sensitivity suite uses the public low-level `BacktestEngine` API in `ExecutionSensitivity/Program.cs` instead of inventing a JSON property.
- The engine has no configurable multi-tick stop gap/slippage amount in this model. The adverse-stop and combined cases therefore test exactly one worse tick, not a manually invented gap. The dataset itself is identical in every run.
- All values remain synthetic engine results, not historical performance or a live execution forecast.

Reproduce the cases from the repository root:

```sh
dotnet run --project examples/community/danny-ichimoku-fibonacci-pullback/ExecutionSensitivity/ExecutionSensitivity.csproj
```
