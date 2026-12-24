# Bytex Run Report — Windows 11 Pro

## Environment

- OS: Windows 11 Pro
- OS version: 10.0.22621
- Architecture: 64-bit
- .NET SDK: 10.0.405
- Commit: 3dced5931591d346ad0ff633471f4f503c1e00bc
- Branch: community/windows-run-report

## Build

Command: dotnet build

Result: Passed.

## Full Test Suite

Command: dotnet test --no-build --logger "console;verbosity=minimal"

| Metric | Result |
| --- | ---: |
| Total | 6229 |
| Passed | 6206 |
| Failed | 0 |
| Skipped | 23 |
| Duration | 835.6 seconds |

## Focused Tests

All 10 shipped-example loading tests passed after rebuilding.

## What Worked

- Solution build succeeded.
- Full test suite completed with zero failures.
- Shipped-example loading tests passed.

## What Broke

An initial test run failed while reading result.json as a strategy document.

The current source already excludes result.json from discovery.
After rebuilding, the focused tests and full suite passed.

The original cause was not independently confirmed.

## Limitations

- 23 tests were skipped.
- Live venue checks were not independently verified.
- No live trading performance is claimed.

## Related Contribution

River ATR Regime Pullback:
https://github.com/BYTEX-TRADE/bytex/pull/1437

## AI Assistance

Yes. AI assisted with troubleshooting and report preparation.
