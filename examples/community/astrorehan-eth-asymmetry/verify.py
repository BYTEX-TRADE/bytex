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
    '2021': ('885c5f178bcba1c4b20ecd6944e9fda4c0264c193c9f18bbb16ad2d8b6cd30aa', Decimal('-146.143088460895')),
    '2022': ('ef5dac7b3dff2cd146bb03dc8108ee3a154b577545a1a9c0794bd28694e4da1c', Decimal('264.228505716320')),
    '2023': ('d58a9567aab0d43aebc9d576bd24081e66323a6c465168cccf24a118c15ea138', Decimal('868.490555062024')),
    '2024': ('aadafa61dfd93a418ed8d7a1e6b24fcc14a2447b5de95a3f21969e9bcc669c0a', Decimal('1234.502607710017')),
    '2025': ('1e3e0af4c225d79bd068c4dc38966e6f2a01d9ad3538a726bf020b4e856d375e', Decimal('1109.483962951875')),
    '2026': ('f64f48c65a7bab6d5607bbc9bd3924ef7b2ddb8ec0cd497cdb97ce5b11c50954', Decimal('1126.961494079007')),
    'continuous': ('67104b6290c74670dc13f0f891a2609171f93ec0c789c8380fd6a615b4ffd212', Decimal('5779.294781581950')),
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
    cfg['engine']['runId'] = f'eth-asymmetry-{period}'
    cfg['start'] = '2021-04-01T00:00:00Z' if first == 2021 else f'{first}-01-01T00:00:00Z'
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
        assert reversed_feeds['fills'] == result['fills']
        # At a shared timestamp, funding can use the preceding bar's close.
        # Every difference in the final balance must come from settlement.
        def before_funding(report):
            return report['currencies'][0]['endingBalance'] - sum(x['amount'] for x in report['funding'])

        assert before_funding(reversed_feeds) == before_funding(result)
        assert reversed_feeds['positions'] == result['positions']

    account, = result['currencies']
    trades = result['trades']
    fills = result['fills']
    fees = sum(Decimal(f['commission'].split()[0]) for f in fills)
    funding = sum(p['amount'] for p in result['funding'])
    start = datetime.fromisoformat(cfg['start'].replace('Z', '+00:00'))
    end = datetime.fromisoformat(cfg['end'].replace('Z', '+00:00'))
    assert result['iterations'] == (end - start).days * 9
    assert all(f['marketKey'] == 'bx-market:v2/BYBIT/ETHUSDT-PERP' for f in fills)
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
        position = positions[entry['eventTime']]
        assert position['tsClosed'] == exit_fill['eventTime']
        decisions += f'{index(entry)},{index(exit_fill)},{side}\n'
        settled = sum(item['amount'] for item in result['funding']
                      if position['tsOpened'] < item['timestamp'] < position['tsClosed'])
        net.append(Decimal(position['realizedPnl'].split()[0]) + settled)
        # Charge an additional commission and tick per fill, leaving sizes fixed.
        extra = sum(Decimal(f['commission'].split()[0]) + Decimal(f['lastQty']) / 100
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
