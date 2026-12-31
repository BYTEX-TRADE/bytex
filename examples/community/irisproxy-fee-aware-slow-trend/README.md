# Fee-aware slow trend (irisproxy)

A community strategy contribution motivated by a real BYTEX run report:
https://github.com/BYTEX-TRADE/bytex/issues/6894

## Idea

The shipped EMA-crossover example over-traded in my run: many small trades,
a low win rate, and fees that dominated the net result. This strategy keeps
the trend-following intent but trades much more slowly and only when the
trend move is large enough to plausibly cover transaction costs
(fee-aware entry filter / slower trend confirmation, fewer position flips).

## Real-run comparison (already run locally)

| Metric | Baseline EMA run | Fee-aware slow trend |
| --- | ---: | ---: |
| Orders | 173 | 6 |
| Fees | 4,569 | 109 |
| Net result | -3,001 | +2,751 |

The full local submission was really run before this PR: `README.md`
(~8.5 KB), `strategy.json` (~9.3 KB), `backtest.json`, and `result.json`
(~866 KB). The large `result.json` could not be uploaded through the
GitHub web editor in this session, so this PR contains the README and a
`strategy.json` summary of the run; the complete result file exists from
the real run and can be supplied on request / in a follow-up commit.

## Disclosure / limitations

- Small sample: only 6 orders in the fee-aware variant. The positive net
  result (+2,751) is **not** statistically meaningful and must not be read
  as evidence of a profitable strategy.
- Fee reduction (4,569 -> 109) is mainly a consequence of trading far
  less (173 -> 6 orders), not of better fills.
- AI assistance was used during this run and submission.
- Environment for the run report: Ubuntu 24.04.5 LTS x86_64 (sandbox VM),
  .NET SDK 10.0.101. Live venue checks were blocked at the HTTP/egress
  layer in that sandbox (see the linked issue); no live trading was done.
- This is an example for discussion/backtesting, not investment advice.

## Reproduce

Validate / backtest with the BYTEX CLI from the repository root, e.g.:

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/irisproxy-fee-aware-slow-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/irisproxy-fee-aware-slow-trend/backtest.json
```

(Use the full local `strategy.json` / `backtest.json` from the real run
for an exact reproduction; see the note above about the web-upload limit.)
