#!/usr/bin/env bash
# Builds, materialises, replays and verifies the whole study. Run from anywhere inside a clone of the repository.
#
#   bash examples/community/gianni04-segregated-carry-cvar/scripts/run_all.sh is
#   bash examples/community/gianni04-segregated-carry-cvar/scripts/run_all.sh oos --allow-oos
#
# Data first (once, from the repository root; checksums in DATA_MANIFEST.json), W = is, then oos for the OOS run:
#   E=examples/community/gianni04-segregated-carry-cvar
#   python $E/scripts/fetch_data.py fetch --window W && python $E/scripts/fetch_data.py csv --window W
#   dotnet run -c Release --project $E/tools/CatalogBuilder -- V data/carry     (V = is, or oos_warm after both windows)
#
# Optional cash benchmark for the ex-post risk review (FRED, not committed); without it the results over cash are
# recorded as "not computed":
#   curl -sSfL -o data/carry/DGS3MO.csv "https://fred.stlouisfed.org/graph/fredgraph.csv?id=DGS3MO"
#
# A previous output folder is renamed with a time suffix, never deleted.
# Environment: DOTNET (default "dotnet"), PYTHON (default python3, else python), JOBS (parallel runs: 1 or 2).
set -euo pipefail
usage() { echo "usage: run_all.sh is | oos --allow-oos" >&2; exit 2; }
WINDOW=${1:-}
OOS_FLAG=()
case "$WINDOW" in
  is) ;;
  oos) [ "${2:-}" = "--allow-oos" ] || { echo "refused: oos needs --allow-oos" >&2; exit 2; }; OOS_FLAG=(--allow-oos) ;;
  *) usage ;;
esac
SCRIPTS=$(cd "$(dirname "$0")" && pwd)
cd "$SCRIPTS/../../../.."
E=examples/community/gianni04-segregated-carry-cvar
DOTNET=${DOTNET:-dotnet}
if [ -z "${PYTHON:-}" ]; then
  if python3 -c '' >/dev/null 2>&1; then PYTHON=python3; else PYTHON=python; fi
fi
JOBS=${JOBS:-2}
[ "$JOBS" -le 2 ] || JOBS=2
BASE=out/gianni04-segregated-carry-cvar
OUT=$BASE/$WINDOW
CATALOG=data/carry/catalog_is
CSV=(--csv data/carry/csv_is)
if [ "$WINDOW" = oos ]; then
  CATALOG=data/carry/catalog_oos_warm
  CSV+=(--csv data/carry/csv_oos)
fi
[ -d "$CATALOG" ] || { echo "missing $CATALOG: build the data first (see the header of this script)" >&2; exit 1; }

# MSBuild needs a native absolute path; pwd -W gives it under Git Bash.
ARTIFACTS="$(pwd -W 2>/dev/null || pwd)/$BASE/artifacts"
echo "== build"
$DOTNET build src/Bytex.Cli/Bytex.Cli.csproj -c Release "-p:ArtifactsPath=$ARTIFACTS" --nologo -v q
$DOTNET build $E/src/SegregatedCarry/SegregatedCarry.csproj -c Release "-p:ArtifactsPath=$ARTIFACTS" --nologo -v q
mkdir -p $BASE/plugins/SegregatedCarry
cp $BASE/artifacts/bin/SegregatedCarry/release/SegregatedCarry.{dll,pdb,deps.json} $BASE/plugins/SegregatedCarry/

echo "== materialise"
# Evidence of an earlier run must not survive a failed one.
if [ -e "$OUT" ]; then mv "$OUT" "$OUT.previous-$(date +%Y%m%dT%H%M%S)"; fi
$PYTHON $E/scripts/make_runs.py "$WINDOW" ${OOS_FLAG[@]+"${OOS_FLAG[@]}"} >/dev/null

run_one() {
  local id=$1
  mkdir -p "$OUT/$id"
  cp "$OUT/configs/$id.json" "$OUT/$id/config.json"
  if ! nice -n 10 $DOTNET $BASE/artifacts/bin/Bytex.Cli/release/bytex.dll --plugins $BASE/plugins \
      backtest --config "$OUT/$id/config.json" --output "$OUT" > "$OUT/$id/cli.log" 2>&1 || [ ! -f "$OUT/$id/result.json" ]; then
    echo "run $id FAILED, see $OUT/$id/cli.log" >&2
    return 1
  fi
  echo "   $id done"
}

echo "== run ($JOBS at a time, low priority)"
RUNS=(01-baseline-segregated-cvar 02-ablation-no-lar-risk-engine 03-counterfactual-unified-margin
      04-ablation-no-deadband-hurdle 05-placebo-zero-funding 06-stress-fees-150pct)
IDS=(determinism-1 determinism-2 "${RUNS[@]}")
for ((i = 0; i < ${#IDS[@]}; i += JOBS)); do
  pids=()
  for id in "${IDS[@]:i:JOBS}"; do
    run_one "$id" & pids+=($!)
  done
  for pid in "${pids[@]}"; do wait "$pid"; done
done

status=0
echo "== verify"
CASH=()
[ ! -f data/carry/DGS3MO.csv ] || CASH=(--cash data/carry/DGS3MO.csv)
DIRS=()
for id in "${RUNS[@]}"; do DIRS+=("$OUT/$id"); done
$PYTHON $E/scripts/verify_backtest.py "${DIRS[@]}" --determinism "$OUT/determinism-1" "$OUT/determinism-2" \
  "${CSV[@]}" ${CASH[@]+"${CASH[@]}"} --json "$OUT/verification.json" --markdown "$OUT/verification.md" \
  | tee "$OUT/verify.log" || status=1
# the last line of the audit names what the ex-post risk review could not compute
NOTICE=$(tail -n 1 "$OUT/verify.log" | grep -o 'CRO not computed.*' || true)
echo "== resimulate (independent Python replay of every run)"
for id in "${RUNS[@]}"; do
  $PYTHON $E/scripts/resimulate.py "$OUT/$id" "${CSV[@]}" || status=1
done
if [ $status -eq 0 ]; then echo "ALL CHECKS PASSED: $OUT/verification.md${NOTICE:+ ($NOTICE)}"; else
  echo "CHECKS FAILED${NOTICE:+ ($NOTICE)}" >&2; fi
exit $status
