#!/usr/bin/env python3
"""Rebuild the Parquet catalog offline from the committed CSV files (Python 3.10+ stdlib only).

Run from the repository root:
    python examples/community/digitaldystopia-369-htf-vwap-pullback/build-catalog.py --in-place

Default output is `catalog-rebuilt/` next to this script; pass `--in-place` to replace `catalog/`.
"""
import argparse, pathlib, shutil, subprocess, sys

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[2]

FILES = [
    {
        "file": "BTCUSDT-1h-2023-2025.csv",
        "candleSeries": "bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider"
    },
    {
        "file": "BTCUSDT-4h-2023-2025.csv",
        "candleSeries": "bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider"
    }
]

def run(*args):
    cmd = ['dotnet', 'run', '--project', str(REPO / 'src/Bytex.Cli'), '--', *args]
    print('+', ' '.join(cmd), flush=True)
    subprocess.run(cmd, cwd=REPO, check=True)

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--in-place', action='store_true', help='replace catalog/ in this strategy directory')
    ap.add_argument('--dir', default=None, help='explicit output catalog directory')
    args = ap.parse_args()
    target = pathlib.Path(args.dir).resolve() if args.dir else (HERE / ('catalog' if args.in_place else 'catalog-rebuilt')).resolve()
    if target.exists():
        shutil.rmtree(target)
    target.mkdir(parents=True)
    run('catalog', 'add-instrument', '-p', str(target), '-f', str(HERE / 'instrument.json'))
    for entry in FILES:
        run('catalog', 'import-csv', '-p', str(target), '-f', str(HERE / 'data' / entry['file']), '-k', 'bars',
            '-i', "bx-market:v2/SIM/BTCUSDT", '--candle-series', entry['candleSeries'],
            '--timestamp-format', 'iso',
            '--columns', 'timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume')
    run('catalog', 'info', '-p', str(target))
    print('Catalog rebuilt at', target)

if __name__ == '__main__':
    main()
