import json
from pathlib import Path
import subprocess
import sys
from fetch import contracts

EX = Path(__file__).resolve().parent.relative_to(Path.cwd())
CLI = Path('src/Bytex.Cli/bin/Release/net10.0/bytex')


def config(key):
    asset = 'ETH' if key.startswith('eth') else 'BTC'
    early = key.endswith('early')
    spot = f'bx-candle:v2/SPOT/{asset}USDT/day/1/last/provider'
    futures = [f'bx-candle:v2/DATED/{asset}USDT_{d:%y%m%d}/day/1/last/provider'
               for d in contracts() if (d.year < 2024) == early]
    feeds = [spot] + futures
    if key == 'reverse':
        feeds.reverse()
    catalog = EX / 'obj' / ('cat20' if key == 'stress' else 'cat10')
    common = dict(omsType='netting', feeModel=dict(kind='makerTaker'), barExecution='ohlcPath',
                  barVolumeShare=0.01, probSlippage=1, fillModelSeed=42)
    return dict(engine=dict(runId='quarterly-' + key, stopOnRuntimeModuleFault=True),
                start='2021-04-01T00:00:00Z' if early else '2024-01-01T00:00:00Z',
                end='2024-01-01T00:00:00Z' if early else '2026-10-01T00:00:00Z',
                venues=[dict(venue='SPOT', accountType='cash', startingBalances=['3000 USDT'], **common),
                        dict(venue='DATED', accountType='margin', baseCurrency='USDT',
                             startingBalances=['7000 USDT'], defaultLeverage=1, **common)],
                data=[dict(catalogPath=str(catalog), dataKind='bars', candleSeries=s) for s in feeds],
                strategies=[dict(providerId='bytex.importable', name='Astrorehan.Quarterly.Basis',
                                 payload=dict(strategyId='Basis-001', spot=spot, futures=futures,
                                              budget=2000, premium=-1 if key == 'always' else 0.015))])


if __name__ == '__main__':
    for name in sys.argv[1:] or ['test', 'repeat', 'reverse', 'early', 'stress', 'always', 'eth', 'eth-early']:
        path = EX / 'backtest.json' if name == 'test' else EX / 'obj' / (name + '.json')
        if name != 'test':
            path.write_text(json.dumps(config(name), indent=2) + '\n')
        else:
            assert config(name) == json.loads(path.read_text())
        subprocess.run([CLI, '--plugins', EX / 'bin/Release/net10.0', 'backtest', '--config', path,
                        '--output', EX / 'obj' / name], check=True)
