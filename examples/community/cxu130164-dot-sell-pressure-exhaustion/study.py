"""Optional paired stress test. No fixture trades, optimizers or historical data."""
import argparse
from bisect import bisect_left
import csv
from decimal import Decimal as D
from fractions import Fraction
from hashlib import sha256
import io
from itertools import combinations, product
import json
from pathlib import Path
from random import Random
from statistics import median
import sys

sys.dont_write_bytecode = True  # Keep generated files out of the example directory.
import replay
import sample
import verify


ACTIVE, HOURS = 720, 744
CASES = ('noise', 'trend', 'shock')
CELLS = list(product((10, 20), (True, False)))  # fee in bp, volume cap
SCALE = 100_000_000
# LF, ASCII, in generation order. Check the inputs as well as every per-seed result.
HASHES = {
    'panel': ('b2eb51c9f559eaecd6a195e43c31cb80d96d01bb537c0a6f16eaa2cc61d374ac',
              '1436a4abf96fee7cf6fa02ea385470cf19aad555b9ecf996049e5411876a0f34'),
    'fresh': ('33ccdc33ca9a4c83e1d3262f52beb74a88c0c482734f8f2a84cb2d78457d1357',
              '37e89b03c9989a580c592704472561af99fc8cf2881e316f4b60cd7301aa495e'),
}


def path(case, seed):
    rng, price = Random(seed), 5_000_000
    for h in range(ACTIVE):
        drift = 0
        if case == 'trend':
            drift = -25 if (seed + h // 120) % 2 else 25
        elif case == 'shock' and h + 1 in (120, 360, 600):
            drift = -800
        close = (price * (10000 + drift + rng.randint(-150, 150)) + 5000) // 10000
        high = max(price, close) + price * rng.randint(0, 50) // 10000
        low = min(price, close) - price * rng.randint(0, 50) // 10000
        yield D(price) / 100, D(high) / 100, D(low) / 100, D(close) / 100, rng.randint(5, 50)
        price = close
    final = D(price) / 100
    yield from [(final, final, final, final, 1000)] * (HOURS - ACTIVE)


def schedules(pool, k):
    """Count all compatible k-subsets and sum their net results in integer 1e-8 USDT."""
    buys = [t.buy for t in pool]
    after = [bisect_left(buys, t.sell + 12) for t in pool]
    units = [int(t.net * SCALE) for t in pool]
    assert all(u == t.net * SCALE for t, u in zip(pool, units))
    # Even the k worst losses cannot exhaust the cash required for a new entry plus fees.
    assert 10000 + sum(min(0, x) for x in sorted(t.net for t in pool)[:k]) >= 1002
    n = len(pool)
    row = [(1, 0)] * (n + 1)  # one empty schedule from any suffix
    for _ in range(k):
        prev, row = row, [(0, 0)] * (n + 1)
        for i in reversed(range(n)):
            skip, a = row[i + 1]
            take, b = prev[after[i]]
            row[i] = skip + take, a + b + take * units[i]
    return row[0]


def check_schedules():
    # Buy 16 is the first compatible buy after sale 4. Trades can be skipped voluntarily.
    pool = [verify.Trade(b, s, True, '', [], D(p)) for b, s, p in
            [(1, 4, '1.00000001'), (2, 9, '-2'), (15, 17, '3'), (16, 17, '-4'), (29, 30, '5')]]
    for k in range(len(pool) + 1):
        possible = [ts for ts in combinations(pool, k)
                    if all(b.buy - a.sell >= 12 for a, b in zip(ts, ts[1:]))]
        assert schedules(pool, k) == (len(possible), sum(t.net * SCALE for ts in possible for t in ts))


def run_id(case, seed, bps, capped, skip):
    mode, gate = ('cap' if capped else 'uncapped'), ('off' if skip else 'on')
    return f'{case}-{seed:02}-{bps}-{mode}-{gate}'


def config(case, seed, bars, bps, capped, skip):
    spec = json.loads(replay.CONFIG.read_text(encoding='utf-8'))
    spec['engine']['runId'] = run_id(case, seed, bps, capped, skip)
    spec.update(start=bars[0].time, end=bars[-1].time)
    if skip:
        spec['strategies'][0]['payload']['skipAttenuation'] = True
    if not capped:
        spec['venues'][0]['barVolumeShare'] = None
    if bps == 20:
        spec['venues'][0]['feeModel'] = {'kind': 'percent', 'rate': 0.002}
    return spec


def metrics(trades, book, report):
    entries = sum(t.legs[0].size < t.legs[0].requested for t in trades)
    if report is None:
        net, fees, dd, fills = book.cash - 10000, book.fees, book.dd, len(book.events)
    else:
        stats = next(c for c in report['currencies'] if c['currency'] == 'USDT')
        net, fees, dd, fills = stats['totalPnl'], D(stats['totalCommissions']), D(stats['maxDrawdown']), len(report['fills'])
    return dict(trades=len(trades), hours=sum(t.sell - t.buy for t in trades), fills=fills,
                partial_buys=entries, partial_sells=sum(len(t.legs) - 2 for t in trades),
                tail=sum(t.sell >= ACTIVE for t in trades), fees=fees, gross=net + fees, net=D(net), dd=dd)


def risk(bars, trade, seed):
    notional = trade.legs[0].size * bars[trade.buy].open
    loss = -trade.net - sum(f.fee for f in trade.legs)
    parts = verify.floor_loss(bars, trade) if trade.reason == 'floor-breach' else None
    return dict(seed=seed, bar=trade.buy + 1, hours=trade.sell - trade.buy, retry=len(trade.legs) > 2,
                rate=Fraction(loss) / Fraction(notional), parts=parts, net=trade.net,
                fills=[(f.index + 1, f.size, bars[f.index].open) for f in trade.legs])


def show_risk(case, rows):
    floor = [r for r in rows if r['parts'] is not None]
    worst = max(rows, key=lambda r: r['rate'])
    print(case, len(rows), len(floor), sum(r['retry'] for r in floor), sum(r['hours'] > 12 for r in rows),
          sum(r['rate'] > Fraction(4, 100) for r in rows), formatted(100 * worst['rate']),
          'at seed', worst['seed'], 'buy bar', worst['bar'])
    if worst['parts'] is not None:
        print('  Worst: to floor, through floor, next open, retries (USDT):', *map(formatted, worst['parts']))
        print('  Buy then sells (bar: BTC @ USDT):', *(f'{i}: {q:.5f} @ {p:.2f};' for i, q, p in worst['fills']),
              'net', formatted(worst['net']), 'USDT')


def paired(folder, case, seed, bars, cells, risks):
    signals = list(verify.candidates(bars))
    executions = {}
    for bps, capped in cells:
        pool = [verify.price_trade(bars, s, capped, bps) for s in signals]
        pair = dict(case=case, seed=seed, bp=bps, share='0.001' if capped else 'null',
                    candidates=len(pool), passes=sum(t.passes for t in pool))
        for tag, skip in [('on', False), ('off', True)]:
            name = run_id(case, seed, bps, capped, skip)
            trades = list(verify.select(pool, skip))
            if folder is None:
                report = None
                book = verify.account(bars, trades)
            else:
                report = verify.load(folder / 'reports' / name / 'result.json')
                try:
                    book = verify.audit(bars, report, capped, trades, name)
                except AssertionError as e:
                    raise AssertionError(f'Failed audit: {name}') from e
            actual = [(f.index, f.side, f.size, bars[f.index].open) for f in book.events.values()]
            assert actual == executions.setdefault((tag, capped), actual), f'Fee changed fills: {name}'
            pair.update({f'{tag}_{key}': val for key, val in metrics(trades, book, report).items()})
            if bps == 10 and capped and not skip:
                risks.extend(risk(bars, t, seed) for t in trades)
        n, units = schedules(pool, pair['on_trades'])
        assert n >= 1
        pair.update(delta=pair['on_net'] - pair['off_net'], gross_delta=pair['on_gross'] - pair['off_gross'],
                    saved=pair['off_fees'] - pair['on_fees'], schedules=n,
                    matched=Fraction(pair['on_net']) - Fraction(units, SCALE * n))
        assert pair['delta'] == pair['gross_delta'] + pair['saved']
        yield pair


def summarize(group, label):
    deltas = [r['delta'] for r in group]
    out = dict(case=label, bp=group[0]['bp'], share=group[0]['share'], pairs=len(group),
               positive=sum(d > 0 for d in deltas), ties=deltas.count(0), negative=sum(d < 0 for d in deltas),
               median=median(deltas), worst=min(deltas), best=max(deltas),
               alternatives=sum(r['schedules'] > 1 for r in group))
    for key in ('on_net', 'off_net', 'delta', 'gross_delta', 'saved', 'matched'):
        out['mean_' + key] = sum(r[key] for r in group) / len(group)
    for side in ('on', 'off'):
        for key in ('trades', 'hours', 'fills', 'partial_buys', 'partial_sells', 'tail'):
            out[f'{side}_{key}'] = sum(r[f'{side}_{key}'] for r in group)
        out[f'{side}_worst_dd'] = max(r[f'{side}_dd'] for r in group)
    return out


def formatted(value):
    if isinstance(value, Fraction):
        value = D(value.numerator) / value.denominator
    return f'{value:.8f}' if isinstance(value, D) else value


def save(work, name, rows, audit):
    out = io.StringIO()
    writer = csv.DictWriter(out, fieldnames=list(rows[0]), lineterminator='\n')
    writer.writeheader()
    for row in rows:
        writer.writerow({k: formatted(v) for k, v in row.items()})
    raw = out.getvalue().encode('ascii')
    if work is not None:
        file = work / name
        if audit:
            assert file.read_bytes() == raw, f'Summary mismatch: {file}'
        else:
            file.write_bytes(raw)
    digest = sha256(raw).hexdigest()
    print(name, len(rows), 'rows; SHA-256', digest)
    return digest


def design(fresh):
    if fresh:
        return ('noise',), [(10, True)], range(25, 121)
    return CASES, CELLS, range(1, 25)


def preflight(fresh):
    """Check every generated input before the first build or catalog import."""
    cases, _, sample_ids = design(fresh)
    inputs, digest = {}, sha256()
    for case, first in product(cases, sample_ids[::6]):
        bars = (b for seed in range(first, first + 6) for b in path(case, seed))
        raw = sample.csv_bytes(bars, 1 + (first - 1) * HOURS)
        inputs[case, first] = raw
        digest.update(raw)
    label = 'fresh' if fresh else 'panel'
    assert digest.hexdigest() == HASHES[label][0], f'{label} input mismatch: check CPython and generator'
    print(label, 'input CSVs in generation order; SHA-256', digest.hexdigest(), flush=True)
    return inputs


def study(work, audit, fresh, inputs):
    cases, cells, sample_ids = design(fresh)
    prefix = 'fresh-' if fresh else ''
    risks, paired_rows = {case: [] for case in cases}, []
    for (case, first), raw in inputs.items():
        group = verify.parse_bars(raw)
        assert len(group) == 6 * HOURS
        paths = {first + i: group[i * HOURS:(i + 1) * HOURS] for i in range(6)}
        for seed, bars in paths.items():
            assert bars[0].time == (sample.START_MS + (1 + (seed - 1) * HOURS) * 3_600_000) * 1_000_000
        # One catalog per six paths, one fresh Engine per bounded run. No parallel workers.
        folder = None if work is None else work / f'{case}-{first:02}'
        if folder is not None:
            if not audit:
                sample.write(folder, raw)
                replay.catalog(folder)
            assert (folder / 'bars.csv').read_bytes() == raw
            assert (folder / 'instrument.json').read_bytes() == sample.INSTRUMENT.encode('ascii')
            specs = [config(case, seed, bars, bp, cap, skip) for seed, bars in paths.items()
                     for bp, cap in cells for skip in (False, True)]
            file = folder / 'runs.json'
            if not audit:
                file.write_text(json.dumps(specs, indent=2), encoding='utf-8')
                replay.run(*replay.BYTEX, '--log-level', 'Warning', '--plugins', work / 'plugins',
                           'backtest', '--config', file.name, '--output', 'reports', cwd=folder, log=folder / 'cli.log')
            assert specs == json.loads(file.read_text(encoding='utf-8'))
        for seed, bars in paths.items():
            paired_rows.extend(paired(folder, case, seed, bars, cells, risks[case]))
        if work is not None:
            print('Audited', 2 * len(paired_rows), 'runs', flush=True)

    summary = []
    for case, (bp, cap) in product(cases, cells):
        key = case, bp, '0.001' if cap else 'null'
        group = [r for r in paired_rows if (r['case'], r['bp'], r['share']) == key]
        assert [r['seed'] for r in group] == list(sample_ids)
        summary.append(summarize(group, case))
        if fresh:
            for i in range(0, len(group), 24):
                block = group[i:i + 24]
                summary.append(summarize(block, f"noise-{block[0]['seed']}-{block[-1]['seed']}"))
    digest = save(work, prefix + 'pairs.csv', paired_rows, audit)
    save(work, prefix + 'summary.csv', summary, audit)
    assert digest == HASHES['fresh' if fresh else 'panel'][1], 'Study fingerprint mismatch'
    print('case bp share | mean net on-off | mean gross on-off | mean fees saved | mean on-minus-matched')
    for r in summary:
        print(r['case'], r['bp'], r['share'], *(formatted(r['mean_' + k]) for k in ('delta', 'gross_delta', 'saved', 'matched')))
    print('On / 10 bp / capped: case trades floor-exits retried-floor >12h gross-loss>4% worst-gross-loss-%')
    for case, rows in risks.items():
        show_risk(prefix + case, rows)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Run without Python optimization; checks require assertions.')
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument('--audit', type=Path, help='verify an existing study directory without running BYTEX')
    modes.add_argument('--reference', action='store_true', help='Python-only estimates and fingerprint check; no Engine or files written')
    parser.add_argument('--part', choices=('panel', 'fresh', 'both'), default='both')
    args = parser.parse_args()
    check_schedules()
    stages = {fresh: preflight(fresh) for fresh in (False, True)
              if args.part in ('both', 'fresh' if fresh else 'panel')}
    if args.reference:
        print('Reference only. No BYTEX runs or reports read; comparing to the published pair hashes.')
    root = None if args.reference else args.audit or replay.prepare('pressure-study-')
    for fresh, inputs in stages.items():
        study(root, args.audit is not None, fresh, inputs)
    print('Reference fingerprints matched.' if args.reference else f'Checked results: {root}')
