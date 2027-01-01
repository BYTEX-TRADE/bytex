#!/usr/bin/env bash
set -euo pipefail

usage() {
    echo "Usage: $0 [holdout|development] [strategy|baseline] [base|double-fee|high-first|low-first]" >&2
}

fixture=${1:-holdout}
document=${2:-strategy}
variant=${3:-base}
case "$fixture" in holdout|development) ;; *) usage; exit 2 ;; esac
case "$document" in strategy|baseline) ;; *) usage; exit 2 ;; esac
case "$variant" in base|double-fee|high-first|low-first) ;; *) usage; exit 2 ;; esac
if (( $# > 3 )); then
    usage
    exit 2
fi

entry_dir=$(cd -- "$(dirname -- "$0")" && pwd -P)
cd -- "$entry_dir/../../.."
root_dir=$(pwd -P)
runtime="$root_dir/.local/path-efficiency"
engine_dll=${BYTEX_CLI_DLL:-$root_dir/src/Bytex.Cli/bin/Release/net10.0/bytex.dll}
if [[ ! -f "$engine_dll" ]]; then
    echo 'Build Bytex in Release or set BYTEX_CLI_DLL to an absolute path to bytex.dll.' >&2
    exit 2
fi

bytex() {
    dotnet "$engine_dll" "$@"
}

catalog_hashes() {
    python3 - "$1" <<'PY'
import hashlib
import sys
from pathlib import Path

catalog = Path(sys.argv[1])
for path in sorted(catalog.rglob("*")):
    if path.is_file() and path.name != ".files-sha256":
        print(hashlib.sha256(path.read_bytes()).hexdigest(), path.relative_to(catalog).as_posix())
PY
}

mkdir -p -- "$runtime"
run_dir=$(mktemp -d "$runtime/run.XXXXXXXX")
catalog="$runtime/catalog-v2-$fixture"
python3 "$entry_dir/generate_fixture.py" --fixture "$fixture" --output "$run_dir/inputs"
if [[ ! -d "$catalog" ]]; then
    build_catalog="$run_dir/catalog"
    bytex catalog add-instrument --path "$build_catalog" --file "$run_dir/inputs/instrument.json"
    bytex catalog import-csv --path "$build_catalog" --file "$run_dir/inputs/bars.csv" --kind bars \
        --instrument 'bx-market:v2/SIM/BTCUSDT' --candle-series 'bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider'
    bytex catalog check --path "$build_catalog"
    cp -- "$run_dir/inputs/manifest.json" "$build_catalog/.fixture.json"
    catalog_hashes "$build_catalog" > "$build_catalog/.files-sha256"
    # Publish only a complete catalog; another run may already have published the same fixture.
    python3 - "$build_catalog" "$catalog" <<'PY'
import errno
import os
import sys
try:
    os.rename(sys.argv[1], sys.argv[2])
except OSError as exc:
    if exc.errno not in (errno.EEXIST, errno.ENOTEMPTY):
        raise
PY
fi
if ! cmp -s -- "$run_dir/inputs/manifest.json" "$catalog/.fixture.json"; then
    echo "Catalog manifest differs from the generated fixture: $catalog" >&2
    exit 1
fi
catalog_hashes "$catalog" > "$run_dir/catalog-sha256"
if ! cmp -s -- "$run_dir/catalog-sha256" "$catalog/.files-sha256"; then
    echo "Catalog files differ from the verified import: $catalog" >&2
    exit 1
fi
bytex catalog check --path "$catalog"

config="$entry_dir/backtest.json"
strategy_path="$entry_dir/strategy.json"
if [[ "$document" == baseline ]]; then
    strategy_path="$entry_dir/baseline-strategy.json"
fi
if [[ "$fixture/$document/$variant" != holdout/strategy/base ]]; then
    variant_config="$run_dir/backtest.json"
    python3 - "$config" "$variant_config" "$catalog" "$strategy_path" "$fixture" "$document" "$variant" <<'PY'
import json
import sys
from pathlib import Path

base, target, catalog, strategy, fixture, document, variant = sys.argv[1:]
config = json.loads(Path(base).read_text(encoding="utf-8"))
config["data"][0]["catalogPath"] = catalog
config["engine"]["runId"] = f"shock-gated-range-breakout-{fixture}-{document}-{variant}"
selected = config["strategies"][0]
selected["payload"]["documentPath"] = strategy
if document == "baseline":
    selected["name"] = "Range Breakout Baseline"
venue = config["venues"][0]
if variant == "double-fee":
    venue["fees"].update(maker=0.002, taker=0.002)
elif variant == "high-first":
    venue["barExecution"] = "highFirst"
elif variant == "low-first":
    venue["barExecution"] = "lowFirst"
Path(target).write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
PY
    config="$variant_config"
fi

bytex documents validate --document "$strategy_path" --catalog "$catalog"
bytex backtest --config "$config" --output "$run_dir/reports" --document-diagnostics
echo "Run evidence: $run_dir"
