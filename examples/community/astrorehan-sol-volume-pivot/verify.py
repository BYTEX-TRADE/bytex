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
    2022: ('c73f25f3490aa3d5404725b77bd6ffcf08eb460a55634a8ea4cee1e97cbcbac9', Decimal('472.12346737335')),
    2023: ('7e713d07141ac56a71b174dcc9ec6d93e30a832b67ac59470eb82ea043da9946', Decimal('1259.15735834180')),
    2024: ('684bcf7978c4593ee281b5d3f214be27044030a486f679a3a206f07182136472', Decimal('1181.80133913521')),
    2025: ('e5db3c1d9767eeb9b979c7f27e0c1db091b4074833b31f9ad9dd9793315ff616', Decimal('1133.36282021396')),
    2026: ('40eb0119dd70e085dd9a40be7c2ce4a951a0b7b7948eaf15f49a61fb5729d10d', Decimal('932.16693777449')),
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
    cfg['engine']['runId'] = f'sol-volume-pivot-{year}'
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
        reversed_feeds = run(cfg, 'funding-first')
        assert reversed_feeds['fills'] == result['fills']
        cfg['data'] = cfg['data'][1:]
        # Removing funding may affect rounded quantities, but not signal timing.
        without_rates = run(cfg, 'no-funding')
        assert not without_rates['funding']
        assert [(x['eventTime'], x['side']) for x in without_rates['fills']] == [
            (x['eventTime'], x['side']) for x in result['fills']]

    account, = result['currencies']
    trades = result['trades']
    fills = result['fills']
    fees = sum(Decimal(f['commission'].split()[0]) for f in fills)
    funding = sum(p['amount'] for p in result['funding'])
    assert result['iterations'] == {2022: 3645, 2023: 3285, 2024: 3294, 2025: 3285, 2026: 3006}[year]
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
    assert hashlib.sha256(decisions.encode()).hexdigest() == reference[year][0]
    assert abs(account['endingBalance'] - 10000 - reference[year][1]) < Decimal('0.01')
    # Charge the observed fills one more taker fee and one more tick each.
    # This sensitivity check holds actual quantities and timestamps constant.
    stressed = account['endingBalance'] - fees - sum(Decimal(f['lastQty']) for f in fills) / 100
    print(year, trades['closedPositions'], 'trades,', account['endingBalance'], 'USDT,',
          stressed, 'USDT after extra costs,', account['maxDrawdownPercent'], '% engine drawdown')


if __name__ == '__main__':
    for period in sys.argv[1:] or ['2025']:
        check(int(period))
