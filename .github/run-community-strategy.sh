#!/usr/bin/env bash
set -u
STRATEGY_DIR="examples/community/muhammadzack-trend-dip-ladder"
RUN_ID="muhammadzack-trend-dip-ladder"
mkdir -p run-logs
fail=0

{
  echo "== dotnet --version"
  dotnet --version
  echo "== git rev-parse HEAD"
  git rev-parse HEAD
  echo "== validate"
} > run-logs/validate.log
if ! dotnet run --project src/Bytex.Cli -c Release --no-build -- documents validate --document "$STRATEGY_DIR/strategy.json" --catalog ./catalog >> run-logs/validate.log 2>&1; then
  echo "VALIDATE_FAILED" >> run-logs/validate.log
  fail=1
fi

if [ "$fail" = "0" ]; then
  echo "== backtest" > run-logs/backtest.log
  if dotnet run --project src/Bytex.Cli -c Release --no-build -- backtest --config "$STRATEGY_DIR/backtest.json" --output ./reports > /tmp/backtest.log 2>&1; then
    cp "reports/$RUN_ID/result.json" "$STRATEGY_DIR/result.json"
    if [ -f "reports/$RUN_ID/summary.txt" ]; then
      cp "reports/$RUN_ID/summary.txt" run-logs/summary.txt
    else
      tail -n 60 /tmp/backtest.log > run-logs/summary.txt
    fi
    tail -n 40 /tmp/backtest.log >> run-logs/backtest.log
  else
    echo "BACKTEST_FAILED" >> run-logs/backtest.log
    tail -n 300 /tmp/backtest.log >> run-logs/backtest.log
    fail=1
  fi
fi

if [ "$fail" = "0" ]; then
  echo "== sweep" > run-logs/sweep.txt
  run_variant() {
    name="$1"
    ov="$2"
    jq --argjson ov "$ov" --arg rid "sweep-$name" \
      '.engine.runId = $rid | .strategies[0].payload.parameterOverrides = $ov' \
      "$STRATEGY_DIR/backtest.json" > "/tmp/sweep-$name.json"
    echo "--- $name $ov" >> run-logs/sweep.txt
    if dotnet run --project src/Bytex.Cli -c Release --no-build -- backtest --config "/tmp/sweep-$name.json" --output ./sweep-reports > "/tmp/sweep-$name.log" 2>&1; then
      if [ -f "sweep-reports/sweep-$name/summary.txt" ]; then
        cat "sweep-reports/sweep-$name/summary.txt" >> run-logs/sweep.txt
      else
        tail -n 30 "/tmp/sweep-$name.log" >> run-logs/sweep.txt
      fi
    else
      echo "VARIANT_FAILED" >> run-logs/sweep.txt
      tail -n 15 "/tmp/sweep-$name.log" >> run-logs/sweep.txt
    fi
  }
  run_variant base '{}'
  run_variant dip2 '{"dipAtr": 2}'
  run_variant dip3 '{"dipAtr": 3}'
  run_variant stop3 '{"stopAtr": 3}'
  run_variant stop5 '{"stopAtr": 5}'
  run_variant target2 '{"targetR": 2}'
  run_variant target3 '{"targetR": 3}'
  run_variant trend120 '{"trendPeriod": 120}'
  run_variant trend480 '{"trendPeriod": 480}'
  run_variant cool60 '{"cooldownBars": 60}'
  run_variant cool360 '{"cooldownBars": 360}'
  run_variant ladder1 '{"rungCount": 1}'
  run_variant ladder3 '{"rungCount": 3}'
  run_variant cap50 '{"maxBalancePct": 50}'
fi

exit $fail
