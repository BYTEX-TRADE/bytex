"""Offline reference for the supplied hourly fixtures. Not a general order matcher."""
from collections import Counter, namedtuple
import csv
from decimal import Decimal as D, ROUND_DOWN, ROUND_HALF_EVEN
from fractions import Fraction
from hashlib import sha256
import io
import json
from pathlib import Path
import sys


Bar = namedtuple('Bar', 'time open high low close volume')
Leg = namedtuple('Leg', 'index side requested size price fee')
Trade = namedtuple('Trade', 'buy sell passes reason legs net')
Book = namedtuple('Book', 'events marks fees cash dd pct')
LOT = D('0.00001')
CSV_HASH = {
    'base': '1660c183537e47a6c5183622c52832cafb6ea817ac591babd1b678cfa62961d0',
    'shifted': '5f957ab10c533eab837c62789a584250732ffa070b44d37bc84d9b47e17e2d2b',
}


def parse_bars(raw):
    rows = csv.reader(io.StringIO(raw.decode('ascii')))
    assert next(rows) == ['timestamp', 'open', 'high', 'low', 'close', 'volume']
    bars = [Bar(int(t) * 1_000_000, *map(D, row)) for t, *row in rows]
    assert all(b.time - a.time == 3_600_000_000_000 for a, b in zip(bars, bars[1:]))
    assert all(0 < b.low <= min(b.open, b.close) <= max(b.open, b.close) <= b.high and b.volume > 0
               for b in bars)
    return bars


def read_bars(path):
    return parse_bars(path.read_bytes())


def checked_tape(raw, name):
    assert sha256(raw).hexdigest() == CSV_HASH[name], f'Unexpected {name} input; check CPython and sample.py'
    bars = parse_bars(raw)
    assert len(bars) == 1490
    return bars


def pressure(block):
    reds = [b for b in block if b.open > b.close and b.volume > 0]
    if len(reds) < 2:
        return None
    vol = sum(b.volume for b in reds)
    loss = sum(1 - Fraction(b.close) / Fraction(b.open) for b in reds)
    return vol, loss / Fraction(vol)


def candidates(bars):
    # First find *all* potential trades, independent of inventory. No ratios rounded to decimal.
    for i in range(11, len(bars)):
        left, right = bars[i-11:i-5], bars[i-5:i+1]
        split, close = left[-1].close, right[-1].close
        floor = min(b.low for b in right)
        if split * 100 <= left[0].open * 99 and close > split and floor * 100 >= 96 * close:
            a, b = pressure(left), pressure(right)
            if a and b and b[0] >= a[0]:
                assert i + 13 < len(bars), 'Not enough settlement bars'
                breach = next((j for j in range(i + 1, i + 13) if bars[j].close < floor), None)
                sell = (breach if breach is not None else i + 12) + 1
                yield i + 1, sell, 2 * b[1] <= a[1], 'floor-breach' if breach is not None else 'time-stop'


def price_trade(bars, signal, capped, bps):
    buy, sell, passes, reason = signal
    limit = (bars[buy - 1].close * D('1.005')).quantize(D('0.01'), rounding=ROUND_DOWN)
    requested = (1000 / limit).quantize(LOT, rounding=ROUND_DOWN)
    # Every candidate on these particular tapes can buy at the next open, at least in part.
    assert bars[buy].open <= limit and 5 <= requested * limit <= 1000 < (requested + LOT) * limit

    def leg(i, side, wanted):
        cap = (bars[i].volume / 1000).quantize(LOT, rounding=ROUND_DOWN)
        size = min(wanted, cap) if capped else wanted
        assert size > 0
        fee = (size * bars[i].open * bps / 10000).quantize(D('0.00000001'), rounding=ROUND_HALF_EVEN)
        return Leg(i, side, wanted, size, limit if side == 'buy' else bars[i].open, fee)

    entry = leg(buy, 'buy', requested)
    legs = [entry]
    left = entry.size
    net = -left * bars[buy].open - entry.fee
    while left:
        exit_leg = leg(sell, 'sell', left)
        legs.append(exit_leg)
        net += exit_leg.size * bars[sell].open - exit_leg.fee
        left -= exit_leg.size
        sell += 1
    return Trade(buy, legs[-1].index, passes, reason, legs, net)


def select(pool, skip):
    # At the final sale the exit bar starts a new window. Its 12th close can signal, not fill.
    first_buy = 0
    for trade in pool:
        if trade.buy >= first_buy and (trade.passes or skip):
            yield trade
            first_buy = trade.sell + 12


def floor_loss(bars, trade):
    """Split the gross loss at a floor exit. These price references need not be executable."""
    entry, first, *later = trade.legs
    price, size = bars[entry.index].open, entry.size
    floor = min(b.low for b in bars[entry.index-6:entry.index])
    close = bars[first.index-1].close
    assert trade.reason == 'floor-breach' and close < floor
    parts = (size * (price - floor), size * (floor - close), size * (close - first.price),
             sum((f.size * (first.price - f.price) for f in later), D(0)))
    assert sum(parts) + sum(f.fee for f in trade.legs) == -trade.net
    return parts


def account(bars, trades):
    """Mark the reference executions without consulting an Engine report."""
    events = {f.index: f for t in trades for f in t.legs}
    assert len(events) == sum(len(t.legs) for t in trades)
    cash = peak = D(10000)
    btc = fees = dd = pct = D(0)
    marks = []
    for i, bar in enumerate(bars):
        if i in events:
            f = events[i]
            delta = f.size if f.side == 'buy' else -f.size
            cash -= delta * bar.open + f.fee
            btc += delta
            fees += f.fee
            assert min(btc, cash) >= 0
        equity = cash + btc * bar.close
        marks.append((bar.time, equity))
        peak = max(peak, equity)
        dd = max(dd, peak - equity)
        pct = max(pct, 100 * (peak - equity) / peak)
    assert btc == 0 and cash - 10000 == sum(t.net for t in trades)
    return Book(events, marks, fees, cash, dd, pct)


def audit(bars, report, capped, trades, run_id='pressure-pair'):
    curve = report['equityCurves']['USDT']
    assert not report['faultedStrategies'] and not report.get('faultedModules') and not report['liquidations']
    assert not report['trades']['openPositions'] and report['trades']['winners'] == sum(t.net > 0 for t in trades)
    assert report['trades']['losers'] == sum(t.net < 0 for t in trades)
    assert report['runId'] == run_id and report['closePositionsAtEnd']
    assert (report['backtestStart'], report['backtestEnd']) == (bars[0].time, bars[-1].time)
    assert len(bars) == report['iterations'] == len(curve)
    assert report['participation'].get('barVolumeShare') == (D('0.001') if capped else None)
    assert len(trades) == report['trades']['closedPositions'] == len(report['positions']) == report['totalPositions']
    for t, position in zip(trades, report['positions']):
        assert position['exitReason'] == t.reason and D(position['peakQuantity']) == t.legs[0].size
        assert (position['tsOpened'], position['tsClosed']) == (bars[t.buy].time, bars[t.sell].time)
        assert position['realizedPnl'] == f'{t.net:.8f} USDT' and D(position['quantity']) == 0

    book = account(bars, trades)
    expected, marks, fees, cash, dd, pct = book
    assert len(expected) == len(report['orders']) == len(report['fills']) == report['totalOrders']
    assert len({o['clientOrderId'] for o in report['orders']}) == len(expected)
    assert len({f['tradeId'] for f in report['fills']}) == len(expected)
    bounded = [f.size for f in expected.values() if f.size < f.requested]
    assert report['participation']['boundedFills'] == len(bounded)
    assert report['participation']['boundedQuantity'] == sum(bounded)
    for leg, order, fill in zip(expected.values(), report['orders'], report['fills'], strict=True):
        i, side, requested, size, price, commission = leg
        bar = bars[i]
        assert order['createdTime'] == bars[i - 1].time and order['tsLast'] == fill['eventTime'] == bar.time
        assert order['timeInForce'] == 'atTheOpen'
        assert order['type'] == ('limit' if side == 'buy' else 'marketToLimit')
        assert order['clientOrderId'] == fill['clientOrderId'] and order['side'] == fill['side'] == side
        assert order['marketKey'] == fill['marketKey'] == 'bx-market:v2/SIM/BTCUSDT'
        assert order['strategyId'] == fill['strategyId'] == 'SellPressure-001'
        assert D(order['price']) == price and D(order['quantity']) == requested
        assert order['status'] == ('expired' if size < requested else 'filled')
        assert D(order['filledQuantity']) == D(fill['lastQty']) == size
        assert order['avgPx'] == D(fill['lastPx']) == bar.open
        assert fill['liquiditySide'] == 'taker'
        assert fill['commission'] == order['quoteCommission'] == f'{commission:.8f} USDT'
        assert order['executedQuoteNotional'] == f'{size * bar.open:.8f} USDT'
    for mark, point in zip(marks, curve, strict=True):
        assert mark == (point['timestamp'], point['equity']), f'Mark mismatch at {mark[0]}'

    # A cash account that never bought BTC has only a USDT row in this Engine.
    currencies = ['BTC', 'USDT'] if trades else ['USDT']
    assert sorted(c['currency'] for c in report['currencies']) == currencies
    stats = next(c for c in report['currencies'] if c['currency'] == 'USDT')
    if trades:
        btc = next(c for c in report['currencies'] if c['currency'] == 'BTC')
        assert btc['startingBalance'] == btc['endingBalance'] == 0
    assert stats['startingBalance'] == 10000 and cash == stats['endingBalance']
    assert cash - 10000 == stats['totalPnl'] == stats['realizedPnl'] == sum(t.net for t in trades)
    assert fees == stats['totalCommissions'] and dd == stats['maxDrawdown']
    assert abs(pct - stats['maxDrawdownPercent']) < D('1e-20')
    return book


def load(path):
    return json.loads(path.read_text(encoding='utf-8'), parse_float=D)


def stable(report):
    return {k: v for k, v in report.items() if k not in ('runStarted', 'runFinished', 'elapsedSeconds')}


def verify(work=None):
    """No directory: check the saved base and compute the two controls in memory, not in BYTEX."""
    if not __debug__:
        raise SystemExit('Assertions must be enabled; do not use Python optimization.')
    if work is None:
        sys.dont_write_bytecode = True
        import sample
        inputs = sample.quick_inputs()
        print('Saved Engine base + Python-only controls; no new Engine runs.')
    else:
        inputs = {name: (work / name / 'bars.csv').read_bytes() for name in CSV_HASH}
    base, shifted = (checked_tape(inputs[name], name) for name in ('base', 'shifted'))
    assert [b[:-1] for b in base] == [b[:-1] for b in shifted]
    assert [(i, b.volume - a.volume) for i, (a, b) in enumerate(zip(base, shifted), 1) if a != b] == [
        (8, D('-0.00001')), (9, D('0.00001'))]
    snapshot = load(Path(__file__).with_name('result.json'))
    runs, tails = {}, {}
    for name, bars, folder in [('base', base, 'base/reports'), ('shifted', shifted, 'shifted/reports'),
                               ('uncapped', base, 'base/uncapped')]:
        capped = name != 'uncapped'
        trades = list(select((price_trade(bars, s, capped, 10) for s in candidates(bars)), False))
        if work is None and name != 'base':
            book = account(bars, trades)
        else:
            report = snapshot if work is None else load(work / folder / 'pressure-pair/result.json')
            book = audit(bars, report, capped, trades)
            if name == 'base' and work is not None:
                assert stable(report) == stable(snapshot), 'Snapshot mismatch'
        runs[name] = book.cash, [(t.buy, t.sell, t.reason) for t in trades]
        if name == 'base':
            parts = floor_loss(bars, trades[0])
            print('First gross loss: to floor, through floor, next open, retries (USDT):',
                  *(f'{p:.8f}' for p in parts))
        tails[name] = [(bars[f.index].time, f.side, f.size, bars[f.index].open, f.fee)
                       for f in list(book.events.values())[-14:]]
        print(f'{name}: {len(book.marks)} marks, {len(book.events)} fills, {dict(Counter(t.reason for t in trades))}; '
              f'USDT gross {book.cash-10000+book.fees:.8f}, fees {book.fees:.8f}, net {book.cash-10000:.8f}, '
              f'DD {book.dd:.8f} ({book.pct:.8f}%)')
    assert runs['base'][1] == runs['uncapped'][1] == [(12, 13, 'floor-breach'), *runs['shifted'][1]]
    assert tails['base'] == tails['shifted'] == tails['uncapped'] and len(tails['base']) == 14
    assert runs['base'][0] - runs['shifted'][0] == D('-9.991')
    assert runs['uncapped'][0] - runs['shifted'][0] == D('-19.88209')
    if work is not None:
        print('Base matches snapshot except timing.')
    print('Same OHLC; one lot removes only the first trade.')
    print('First net vs shifted: -9.99100000 USDT capped, -19.88209000 USDT uncapped.')


if __name__ == '__main__':
    if len(sys.argv) > 2:
        raise SystemExit('Usage: python verify.py [REPLAY_DIRECTORY]')
    verify(Path(sys.argv[1]) if len(sys.argv) > 1 else None)
