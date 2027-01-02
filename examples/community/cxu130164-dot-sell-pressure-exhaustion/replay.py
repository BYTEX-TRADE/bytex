"""Build the plugin, run the three BYTEX replays and verify them without modifying the snapshot."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import mkdtemp

sys.dont_write_bytecode = True
import sample
import verify


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
CLI = ROOT / 'src/Bytex.Cli'
CONFIG = HERE / 'backtest.json'
BYTEX = ('dotnet', CLI / 'bin/Release/net10.0/bytex.dll')


def run(*cmd, cwd=ROOT, log=None):
    print('+', *cmd, flush=True)
    if log is None:
        subprocess.run(cmd, cwd=cwd, check=True)
        return
    with log.open('xb') as output:
        try:
            subprocess.run(cmd, cwd=cwd, stdout=output, stderr=subprocess.STDOUT, check=True)
        except subprocess.CalledProcessError as exc:
            raise SystemExit(f'BYTEX exited {exc.returncode}; see {log}') from exc


def prepare(prefix):
    if not __debug__:
        raise SystemExit('Verification requires assertions. Do not use Python optimization.')
    (ROOT / 'data').mkdir(exist_ok=True)
    work = Path(mkdtemp(prefix=prefix, dir=ROOT / 'data'))
    print('Working directory:', work, flush=True)
    run('dotnet', 'build', CLI, '-c', 'Release')
    run('dotnet', 'build', HERE / 'Plugin', '-c', 'Release')
    run('dotnet', 'test', HERE / 'Tests', '-c', 'Release')

    plugins = work / 'plugins'
    plugins.mkdir()
    shutil.copy(HERE / 'Plugin/bin/Release/net10.0/SellPressureExhaustion.dll', plugins)
    return work


def catalog(tape):
    spec = json.loads(CONFIG.read_text(encoding='utf-8'))
    run(*BYTEX, 'catalog', 'add-instrument', '--path', 'catalog', '--file', 'instrument.json', cwd=tape)
    run(*BYTEX, 'catalog', 'import-csv', '--path', 'catalog', '--file', 'bars.csv', '--kind', 'bars',
        '--instrument', spec['strategies'][0]['payload']['marketKey'], '--timestamp-format', 'unix_ms',
        '--candle-series', spec['data'][0]['candleSeries'], cwd=tape)
    run(*BYTEX, 'catalog', 'check', '--path', 'catalog', cwd=tape)


def main():
    tapes = sample.quick_inputs()
    for name, raw in tapes.items():
        verify.checked_tape(raw, name)  # Reject a different generator sequence before building anything.
    work = prepare('pressure-')
    backtest = (*BYTEX, '--plugins', work / 'plugins', 'backtest', '--config')
    for name, raw in tapes.items():
        tape = work / name
        sample.write(tape, raw)
        catalog(tape)
        run(*backtest, CONFIG, '--output', 'reports', cwd=tape)

    # Null removes the simulator's whole-bar volume limit; omitting the key would apply its default.
    spec = json.loads(CONFIG.read_text(encoding='utf-8'))
    spec['venues'][0]['barVolumeShare'] = None
    control = work / 'uncapped.json'
    control.write_text(json.dumps(spec, indent=2), encoding='utf-8')
    run(*backtest, control, '--output', 'uncapped', cwd=work / 'base')
    run(sys.executable, HERE / 'verify.py', work)
    print('Engine result:', work / 'base/reports/pressure-pair/result.json')


if __name__ == '__main__':
    argparse.ArgumentParser(description=__doc__).parse_args()
    main()
