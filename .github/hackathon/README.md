# DoraHacks repository setup

## Labels

| Label | Use |
| --- | --- |
| `hackathon` | Mark all DoraHacks submissions and starter issues. |
| `run-report` | Identify participant quick-start and live venue reports. |
| `shortlisted` | The submission passed the team's technical check. Final acceptance follows the eligibility check after the deadline. |
| `bounty-accepted` | The submission passed review and the participant is eligible. It counts toward the Volume bonus; paid places in each track go to the strongest accepted submissions. |
| `duplicate` | Link a good-faith duplicate to the earlier submission and count it once. Credit the first reporter of a bug. |
| `spam` | The submission is spam and does not qualify for payment. |

## Review and eligibility

Submit by **6 January 2027, 23:59 UTC**. The BYTEX team reviews each submission and gives feedback on anything that needs correction. You can update your submission until the deadline. We retry checks affected by our infrastructure without penalizing you.

- **Run reports.** Use the [run report form](../ISSUE_TEMPLATE/run-report.yml). It applies `run-report` and `hackathon` automatically. A missing label alone does not disqualify an entry. We count one report per person and review updates together. A well-documented failure can qualify just as a successful run can.
- **Strategies.** Follow the [community strategy instructions](../../examples/community/README.md) for JSON or C#. Changing only the numbers in an example does not qualify as an original strategy.
- **Indicator and sandbox claims.** Your first pull request for a listed indicator is your indicator claim. Your first pull request for a listed exchange is your sandbox claim. No separate comment or assignment is needed. A later pull request in the same track does not replace the first, even if the first needs changes.

After the deadline, organizers check Discord membership and the DoraHacks submission before applying `bounty-accepted`. Starring the repository is optional. We close track pull requests after review without merging them. No reward depends on a merge.

## Fork workflow approval

GitHub CI is not required for acceptance. You do not need to wait for workflow approval.

For maintainers, in repository **Settings → Actions → General → Approval for running fork pull request workflows from contributors**, select **Require approval for first-time contributors who are new to GitHub**. The GitHub API policy value is `first_time_contributors_new_to_github`.

## Starter issues

The indicator track covers only the eight indicators below. The sandbox track covers the six listed exchanges. Several people may submit work for the same task. Judges compare accepted submissions by quality under the published criteria. For a tie on the same indicator or exchange, the earlier submission wins.

### Indicators

- [Add Williams %R to Bytex.Indicators](issues/williams-percent-r.md)
- [Add Stochastic RSI (Stoch RSI) to Bytex.Indicators](issues/stochastic-rsi.md)
- [Add TRIX to Bytex.Indicators](issues/trix.md)
- [Add Kaufman’s Adaptive Moving Average (KAMA) to Bytex.Indicators](issues/kama.md)
- [Add Triple Exponential Moving Average (TEMA) to Bytex.Indicators](issues/tema.md)
- [Add Chaikin Money Flow (CMF) to Bytex.Indicators](issues/chaikin-money-flow.md)
- [Add Vortex Indicator to Bytex.Indicators](issues/vortex.md)
- [Add Choppiness Index to Bytex.Indicators](issues/choppiness.md)

### Exchange sandboxes

- [Add an OKX sandbox configuration for public BTC/USDT spot data](issues/sandbox-okx.md)
- [Add a Bybit sandbox configuration for public BTC/USDT spot data](issues/sandbox-bybit.md)
- [Add a Kraken sandbox configuration for public BTC/USD spot data](issues/sandbox-kraken.md)
- [Add a Bitget sandbox configuration for public BTC/USDT spot data](issues/sandbox-bitget.md)
- [Add a Gate sandbox configuration for public BTC/USDT spot data](issues/sandbox-gate.md)
- [Add a Hyperliquid sandbox configuration for public BTC perpetual data](issues/sandbox-hyperliquid.md)

## Awards

| Track | Funded submissions | Per paid place |
| --- | ---: | ---: |
| Run report | 40 | $5 |
| Community strategy | 15 | $50 |
| Indicator | 4 across the 8 starter indicators | $50 |
| Exchange sandbox | 6, one per exchange | $20 |

The top five participants by volume of accepted work also receive a bonus. A qualifying bug report with a failing test earns three Volume points.
