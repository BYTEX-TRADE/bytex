"""Check two local Engine runs against the submitted report, preserving decimal precision."""
import json
from datetime import datetime
from decimal import Decimal
from pathlib import Path

root = Path(__file__).resolve().parent
run_id = json.loads((root / 'backtest.json').read_text())['engine']['runId']


def read(path):
    data = json.loads(path.read_text(), parse_float=Decimal)
    for key in ('runStarted', 'runFinished', 'elapsedSeconds'):
        del data[key]
    return data


report = read(root / 'result.json')
for run in ('first', 'second'):
    assert read(root / 'obj' / run / run_id / 'result.json') == report, run

account, = report['currencies']
trades = report['trades']
fees = sum(Decimal(f['commission'].split()[0]) for f in report['fills'])
funding = sum(p['amount'] for p in report['funding'])
assert report['iterations'] == 2190 + 1095 and not report['faultedStrategies']
assert report['totalOrders'] == len(report['fills']) == 2 * trades['closedPositions'] > 0
assert trades['openPositions'] == 0 and account['unrealizedPnl'] == 0
assert fees == account['totalCommissions']
assert account['startingBalance'] == 10000 and account['currency'] == 'USDT'
assert account['endingBalance'] == 10000 + account['totalPnl'] + funding
# Expected UTC decisions from an independent pass over raw Bybit candles.
# Each market order arrives 100 ms after the signal close.
signals = [
    ('2025-02-19T12:00:00+00:00', 'buy'),
    ('2025-02-28T12:00:00+00:00', 'buy'),
    ('2025-03-24T12:00:00+00:00', 'buy'),
    ('2025-03-28T16:00:00+00:00', 'sell'),
    ('2025-04-04T00:00:00+00:00', 'buy'),
    ('2025-04-09T04:00:00+00:00', 'sell'),
    ('2025-05-08T04:00:00+00:00', 'buy'),
    ('2025-05-22T16:00:00+00:00', 'buy'),
    ('2025-06-11T04:00:00+00:00', 'buy'),
    ('2025-08-08T08:00:00+00:00', 'buy'),
    ('2025-10-23T04:00:00+00:00', 'buy'),
    ('2025-11-03T16:00:00+00:00', 'sell'),
    ('2025-11-17T04:00:00+00:00', 'buy'),
    ('2025-11-18T04:00:00+00:00', 'buy'),
]
entries = report['fills'][::2]
assert len(entries) == len(signals)
for fill, (time, side) in zip(entries, signals):
    assert fill['eventTime'] == int(datetime.fromisoformat(time).timestamp()) * 1_000_000_000 + 100_000_000
    assert fill['side'] == side
print(run_id, trades['closedPositions'], 'trades,', funding, 'net funding,', account['endingBalance'], 'USDT')
