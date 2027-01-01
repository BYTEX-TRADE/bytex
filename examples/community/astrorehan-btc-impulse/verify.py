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
    2021: ('a5b0140d947d1159d2cad1354d29a07654c429cfa5aaf3cce4bc1ca71d2c918b', Decimal('715.4065562787100')),
    2022: ('41245f62c81d3613a1b061e7bf31512199013a67925e0f7b1b738d1ecad3e5a5', Decimal('586.2992479382750')),
    2023: ('60150c61b4799b85062dc06c05bf8234660060e56e681f96ef4bc28681b19a79', Decimal('1718.7654483554540')),
    2024: ('91c84eeb72a64d8a6beb707eeb6e0a7b8d65f2e46bffc136f6cb31cb6d3bcabf', Decimal('1073.1141726341620')),
    2025: ('1c2b73dcede94379deb7b4a5106db668503ad24aa6088945f88e91b79f6929c2', Decimal('750.9727066252550')),
    2026: ('de9f1360b4b0b1e81072eb8bad8bd5af4165ed3752cd7d8c6e7a469d06785908', Decimal('689.8624361869500')),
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
    cfg['engine']['runId'] = f'btc-impulse-{year}'
    cfg['start'] = '2021-04-01T00:00:00Z' if year == 2021 else f'{year}-01-01T00:00:00Z'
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
        eth, btc, rates = cfg['data']
        cfg['data'] = [btc, eth, rates]
        reversed_feeds = run(cfg, 'btc-first')
        assert reversed_feeds['fills'] == result['fills']
        assert reversed_feeds['currencies'] == result['currencies']
        cfg['data'] = [btc, rates]
        missing = run(cfg, 'missing-eth')
        assert missing['iterations'] == 3285 and missing['totalOrders'] == 0

    account, = result['currencies']
    trades = result['trades']
    fills = result['fills']
    fees = sum(Decimal(f['commission'].split()[0]) for f in fills)
    funding = sum(p['amount'] for p in result['funding'])
    days = {2021: 275, 2022: 365, 2023: 365, 2024: 366, 2025: 365, 2026: 334}[year]
    assert result['iterations'] == days * 15
    assert all(f['marketKey'] == 'bx-market:v2/BYBIT/BTCUSDT-PERP' for f in fills)
    assert result['totalOrders'] == len(fills) == 2 * trades['closedPositions'] > 0
    assert trades['openPositions'] == 0 and account['unrealizedPnl'] == 0
    assert fees == account['totalCommissions']
    assert account['startingBalance'] == 10000 and account['currency'] == 'USDT'
    assert account['endingBalance'] == 10000 + account['totalPnl'] + funding

    start = int(datetime(year, 4 if year == 2021 else 1, 1, tzinfo=timezone.utc).timestamp()) * 10**9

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
    stressed = account['endingBalance'] - fees - sum(Decimal(f['lastQty']) for f in fills) / 10
    net_trades = [
        Decimal(position['realizedPnl'].split()[0]) + sum(
            item['amount'] for item in result['funding']
            if position['tsOpened'] < item['timestamp'] < position['tsClosed'])
        for position in result['positions']
    ]
    assert sum(net_trades) + 10000 == account['endingBalance']
    print(year, 'net P&L without the best trade:', sum(net_trades) - max(net_trades))
    print(year, trades['closedPositions'], 'trades,', account['endingBalance'], 'USDT,',
          stressed, 'USDT after extra costs,', account['maxDrawdownPercent'], '% engine drawdown')


if __name__ == '__main__':
    for period in sys.argv[1:] or ['2025']:
        check(int(period))
