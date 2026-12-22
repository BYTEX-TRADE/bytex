"""Run from the repository root after building the plugin and fetching the catalogs."""
import hashlib
import json
import subprocess
import sys
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

root = Path(__file__).resolve().parent
cli = Path('src/Bytex.Cli/bin/Release/net10.0/bytex')
# SHA-256 of zero-based entry bar, exit bar and direction from an independent
# Decimal calculation on Bybit candles rounded to the replay tick (ties to even).
reference = {
    2023: '6eaa8af4ea1bb0cb6888a17bc7edbb73935eae604dadf9993b37a1574be8a017',
    2024: '3db751aa15ed832a91fe4560837a8df322e40abdb5b4b4771fe1acf5af3eb733',
    2025: 'b363d5de857eb550edd1671dcb61c669b081b589408f495b777ff87af7fd4223',
    2026: '1a6d1908258a3729e0b4d2e4fba5bb905bdb06f802570fd72ce3e283f4484d40',
}


def read(path):
    result = json.loads(path.read_text(), parse_float=Decimal)
    for key in ('runStarted', 'runFinished', 'elapsedSeconds'):
        del result[key]
    return result


def run(cfg, case):
    config = root / 'obj' / (case + '.json')
    config.write_text(json.dumps(cfg))
    output = root / 'obj' / case
    subprocess.run([cli, '--plugins', root / 'bin/Release/net10.0', 'backtest',
                    '--config', config, '--output', output], check=True, stdout=subprocess.DEVNULL)
    result = read(output / cfg['engine']['runId'] / 'result.json')
    assert not result['faultedStrategies']
    return result


def check(year):
    cfg = json.loads((root / 'backtest.json').read_text())
    cfg['engine']['runId'] = f'sol-funding-squeeze-{year}'
    cfg['start'] = f'{year}-01-01T00:00:00Z'
    cfg['end'] = '2026-12-01T00:00:00Z' if year == 2026 else f'{year+1}-01-01T00:00:00Z'
    last = '11-30' if year == 2026 else '12-31'
    cfg['strategies'][0]['payload']['flattenAt'] = f'{year}-{last}T20:00:00Z'
    for feed in cfg['data']:
        feed['catalogPath'] = feed['catalogPath'].replace('obj/2025', f'obj/{year}')
    subprocess.run([cli, 'catalog', 'check', '--path', cfg['data'][0]['catalogPath']], check=True)
    result = run(cfg, 'first')
    assert result == run(cfg, 'second')
    if year == 2025:
        assert result == read(root / 'result.json')
        cfg['data'].reverse()
        assert run(cfg, 'funding-first')['fills'] == result['fills']
        cfg['data'] = cfg['data'][1:]
        assert run(cfg, 'no-funding')['totalOrders'] == 0

    account, = result['currencies']
    trades = result['trades']
    fills = result['fills']
    fees = sum(Decimal(f['commission'].split()[0]) for f in fills)
    funding = sum(p['amount'] for p in result['funding'])
    assert result['iterations'] == {2023: 365, 2024: 366, 2025: 365, 2026: 334}[year] * 9
    assert result['totalOrders'] == len(fills) == 2 * trades['closedPositions'] > 0
    assert trades['openPositions'] == 0 and account['unrealizedPnl'] == 0
    assert fees == account['totalCommissions']
    assert account['startingBalance'] == 10000 and account['currency'] == 'USDT'
    assert account['endingBalance'] == 10000 + account['totalPnl'] + funding

    start = int(datetime(year, 1, 1, tzinfo=timezone.utc).timestamp()) * 10**9

    def index(fill):
        elapsed = fill['eventTime'] - start - 100_000_000
        bars, remainder = divmod(elapsed, 14_400 * 10**9)
        assert remainder == 0
        return bars - 1

    decisions = ''
    for entry, exit_fill in zip(fills[::2], fills[1::2]):
        side = 1 if entry['side'] == 'buy' else -1
        assert entry['side'] != exit_fill['side']
        decisions += f'{index(entry)},{index(exit_fill)},{side}\n'
    assert hashlib.sha256(decisions.encode()).hexdigest() == reference[year]
    # Charge the observed fills one more taker fee and one more tick each.
    # This sensitivity check holds actual quantities and timestamps constant.
    stressed = account['endingBalance'] - fees - sum(Decimal(f['lastQty']) for f in fills) / 100
    print(year, trades['closedPositions'], 'trades,', account['endingBalance'], 'USDT,',
          stressed, 'USDT after extra costs,', account['maxDrawdownPercent'], '% engine drawdown')


if __name__ == '__main__':
    for period in sys.argv[1:] or ['2025']:
        check(int(period))
