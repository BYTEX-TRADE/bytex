"""Run from the repository root after building the plugin and fetching the catalogs."""
import hashlib
import json
import subprocess
import sys
from datetime import datetime
from decimal import Decimal
from pathlib import Path

root = Path(__file__).resolve().parent
cli = Path('src/Bytex.Cli/bin/Release/net10.0/bytex')
# SHA-256 of zero-based entry bar, exit bar and direction from an independent
# Decimal calculation on Bybit candles rounded to the replay tick (ties to even).
reference = {
    '2021': ('9a1912ab0e11451dcc494984ab1832b228d9c3a7c8798bc84d37c01c5349416f', Decimal('-10.3614995602309')),
    '2022': ('b83d717d03ecb6fe6fd75e66e6caabe7e99c872866b42aef02374d9569422ed1', Decimal('592.2230705829780')),
    '2023': ('f3ba47cd1c353679683689c8dbfd63db530263c6023cbb783ca474b168a9eea6', Decimal('235.8760510932674')),
    '2024': ('d53722d7503f2152c9ed2e3049c3f54845921eeaa3c5fbd19cc549c98e60b8a5', Decimal('246.8998804391277')),
    '2025': ('beb542220cea6a87e7dbf42b16eb511c9f64994bbba1cd6fcd45cd1e696d9e41', Decimal('839.7774942878717')),
    '2026': ('6194b7230084aafc930b6de2c4e0fbd06f0259a0c038faa6c39e593edbb09e3c', Decimal('350.9986825925000')),
    'continuous': ('0cb6c7a00c183ffbda5af904912b16f291065d24e61694766e00d1e1cdc4e0d1', Decimal('2731.7951945661217')),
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


def drawdown_with_funding(result):
    payments = {}
    for item in result['funding']:
        payments[item['timestamp']] = payments.get(item['timestamp'], 0) + item['amount']
    peak = Decimal(10000)
    funding = drawdown = 0
    for point in result['equityCurves']['USDT']:
        funding += payments.pop(point['timestamp'], 0)
        equity = point['equity'] + funding
        peak = max(peak, equity)
        drawdown = max(drawdown, 100 * (peak - equity) / peak)
    assert not payments and equity == result['currencies'][0]['endingBalance']
    return drawdown


def check(period):
    years = range(2021, 2027) if period == 'continuous' else [int(period)]
    first, last = years[0], years[-1]
    cfg = json.loads((root / 'backtest.json').read_text())
    cfg['engine']['runId'] = f'xrp-range-density-{period}'
    cfg['start'] = '2021-07-01T00:00:00Z' if first == 2021 else f'{first}-01-01T00:00:00Z'
    cfg['end'] = '2026-12-01T00:00:00Z' if last == 2026 else f'{last+1}-01-01T00:00:00Z'
    day = '11-30' if last == 2026 else '12-31'
    cfg['strategies'][0]['payload']['flattenAt'] = f'{last}-{day}T20:00:00Z'
    cfg['data'] = [
        {**feed, 'catalogPath': feed['catalogPath'].replace('obj/2025', f'obj/{year}')}
        for year in years for feed in cfg['data']
    ]
    for feed in cfg['data'][::2]:
        subprocess.run([cli, 'catalog', 'check', '--path', feed['catalogPath']], check=True)
    result = run(cfg, 'first')
    assert result == run(cfg, 'second')
    if period == '2025':
        assert result == read(root / 'result.json')
        cfg['data'].reverse()
        reversed_feeds = run(cfg, 'funding-first')
        # With funding first, the preceding bar prices each settlement.
        # Changed balances can alter later quantities but never the signal.
        def executions(report):
            return [(f['eventTime'], f['side'], f['lastPx']) for f in report['fills']]

        assert executions(reversed_feeds) == executions(result)
        previous_close_balance = Decimal('10838.3894570850371')
        assert abs(reversed_feeds['currencies'][0]['endingBalance'] - previous_close_balance) < Decimal('0.01')

    account, = result['currencies']
    trades = result['trades']
    fills = result['fills']
    fees = sum(Decimal(f['commission'].split()[0]) for f in fills)
    funding = sum(p['amount'] for p in result['funding'])
    start = datetime.fromisoformat(cfg['start'].replace('Z', '+00:00'))
    end = datetime.fromisoformat(cfg['end'].replace('Z', '+00:00'))
    assert result['iterations'] == (end - start).days * 9
    assert all(f['marketKey'] == 'bx-market:v2/BYBIT/XRPUSDT-PERP' for f in fills)
    assert result['totalOrders'] == len(fills) == 2 * trades['closedPositions'] > 0
    assert trades['openPositions'] == 0 and account['unrealizedPnl'] == 0
    assert fees == account['totalCommissions']
    assert account['startingBalance'] == 10000 and account['currency'] == 'USDT'
    assert account['endingBalance'] == 10000 + account['totalPnl'] + funding

    start_ns = int(start.timestamp()) * 10**9

    def index(fill):
        elapsed = fill['eventTime'] - start_ns - 100_000_000
        bars, remainder = divmod(elapsed, 14_400 * 10**9)
        assert remainder == 0
        return bars - 1

    decisions = ''
    net = []
    stressed = []
    positions = {p['tsOpened']: p for p in result['positions']}
    for entry, exit_fill in zip(fills[::2], fills[1::2]):
        side = 1 if entry['side'] == 'buy' else -1
        assert entry['side'] != exit_fill['side']
        assert entry['lastQty'] == exit_fill['lastQty']
        assert 1 <= index(exit_fill) - index(entry) <= 6
        assert entry['liquiditySide'] == exit_fill['liquiditySide'] == 'taker'
        position = positions[entry['eventTime']]
        assert position['tsClosed'] == exit_fill['eventTime']
        decisions += f'{index(entry)},{index(exit_fill)},{side}\n'
        settled = sum(item['amount'] for item in result['funding']
                      if position['tsOpened'] < item['timestamp'] < position['tsClosed'])
        net.append(Decimal(position['realizedPnl'].split()[0]) + settled)
        # Charge an additional commission and tick per fill, leaving sizes fixed.
        extra = sum(Decimal(f['commission'].split()[0]) + Decimal(f['lastQty']) / 10000
                    for f in (entry, exit_fill))
        stressed.append(net[-1] - extra)

    digest, expected = reference[period]
    assert hashlib.sha256(decisions.encode()).hexdigest() == digest
    assert sum(net) + 10000 == account['endingBalance']
    assert abs(sum(net) - expected) < Decimal('0.01')
    print(period, len(net), 'trades,', account['endingBalance'], 'USDT,',
          account['maxDrawdownPercent'], '% engine drawdown,',
          drawdown_with_funding(result), '% drawdown with funding')
    print(period, 'net USDT excluding best', sum(net) - max(net),
          'extra costs', sum(stressed), 'both', sum(stressed) - max(stressed))


if __name__ == '__main__':
    for period in sys.argv[1:] or ['2025']:
        check(period)
