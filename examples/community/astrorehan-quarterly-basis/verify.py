"""Rebuild fills from archived daily prices and compare both ledgers to the engine."""
import json
from datetime import datetime, timezone
from decimal import Decimal as D
from study import EX, closes, study


def read(path):
    return json.loads(path.read_text(), parse_float=D)


def stable(report):
    return {k: v for k, v in report.items() if k not in
            ('runId', 'runStarted', 'runFinished', 'elapsedSeconds')}


def check(key, report):
    asset = 'ETH' if key.startswith('eth') else 'BTC'
    fee = 20 if key == 'stress' else 10
    threshold = -10000 if key == 'always' else 150
    _, trades, marks = study(asset, key.endswith('early'), fee=fee, screen=threshold)
    tick = D('.1') if asset == 'BTC' else D('.01')
    cash, margin = D(3000), D(7000)
    spot = closes(asset + 'USDT')
    expected = []
    for name, start, end, qty, pnl in trades:
        future = closes(name)
        cash_before = cash
        for t, entering in ((start, True), (end, False)):
            sign = 1 if entering else -1
            s = spot[t][0] + sign * D('.01')
            f = future[t][0] - sign * tick
            cash -= qty * s * (sign + D(fee)/10000)
            expected.append((t, 'bx-market:v2/SPOT/' + asset + 'USDT', 'buy' if entering else 'sell', qty, s))
            expected.append((t, 'bx-market:v2/DATED/' + name, 'sell' if entering else 'buy', qty, f))
        margin += pnl - (cash - cash_before)
    actual = []
    for fill in report['fills']:
        t = datetime.fromtimestamp(fill['eventTime'] // 10**9, timezone.utc)
        assert t.hour == t.minute == t.second == 0
        actual.append((t.date(), fill['marketKey'], fill['side'], D(fill['lastQty']), D(fill['lastPx'])))
    assert sorted(actual) == sorted(expected), (key, set(actual) ^ set(expected))
    assert len(report['orders']) == len(expected) and all(r['status'] == 'filled' for r in report['orders'])
    assert not any(report[k] for k in ('faultedStrategies','funding','liquidations'))
    assert not report['trades']['openPositions']
    balances = {r['accountId']:r['total'] for r in report['accounts'] if r['currency'] == 'USDT'}
    for account, total in [('SPOT-001',cash), ('DATED-001',margin)]:
        assert abs(total - balances[account]) < D('.01'), (key, account, total, balances)
    stats = next(c for c in report['currencies'] if c['currency'] == 'USDT')
    assert abs(stats['endingBalance'] - cash - margin) < D('.01')
    assert abs(stats['totalPnl'] - sum(r[-1] for r in trades)) < D('.01')
    curve = {datetime.fromtimestamp(p['timestamp'] // 10**9, timezone.utc).date(): p['equity']
             for p in report['equityCurves']['USDT']}
    assert all(abs(curve[t] - equity) < D('.01') for t, equity in marks.items())
    if key in ('test','repeat','reverse'):
        assert stable(report) == stable(read(EX / 'result.json'))
    print(key, len(trades), 'pairs', len(actual), 'fills', stats['endingBalance'], stats['maxDrawdownPercent'])


if __name__ == '__main__':
    for name in ('test','repeat','reverse','stress','early','always','eth','eth-early'):
        check(name, read(EX / 'obj' / name / ('quarterly-' + name) / 'result.json'))
