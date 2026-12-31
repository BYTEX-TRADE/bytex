#!/usr/bin/env python3
"""Works out the results of this entry a second time, without the Engine and without .NET.

    python3 check.py                 result.json and the five results in compare/
    python3 check.py --tables        every row of every table, for all coins (94 MB of prices)
    python3 check.py --tables ETH    only the rows of these coins

The prices are the files of the data command, from ./data/floorkeeper/raw or else from data.binance.vision. Each has to match its
SHA-256 in checksums.csv. The rule and the account are written out here again, and share no code with the strategy or the Engine.
It needs Python 3.9 or later and nothing else. The exit code is 0 when everything matches and 2 when something does not.
"""
import argparse
import csv
import hashlib
import io
import json
import sys
import urllib.request
import zipfile
from bisect import bisect_left, bisect_right
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor
from datetime import datetime, timezone
from decimal import ROUND_CEILING, ROUND_FLOOR, ROUND_HALF_EVEN, ROUND_HALF_UP, Decimal as D
from itertools import zip_longest
from pathlib import Path

ENTRY = Path(__file__).resolve().parent
RAW = Path('data/floorkeeper/raw')
HOUR = 3_600_000  # Every time below is in milliseconds.
CENT = D('0.01')
SMALLEST = D('0.00000001')  # What a balance is rounded to.

# Where the coins of a table come from, and what it changes in backtest.json.
TABLES = {
    'payrolls-125': ('instruments.csv', {}),
    'payrolls-150': ('instruments.csv', {'wage': '8333.33', 'amount': '8333.33'}),
    'payrolls-200': ('instruments.csv', {'wage': '6250', 'amount': '6250'}),
    'eth-worst-drop-40': ('instruments.csv', {'worstDrop': '0.40'}),
    'eth-worst-drop-60': ('instruments.csv', {'worstDrop': '0.60'}),
    'eth-checks-hourly': ('instruments.csv', {'checkEveryHours': '1'}),
    'eth-sold-once': ('instruments.csv', {'rebalance': False}),
    'eth-wages-in-dollars': ('instruments.csv', {'worstDrop': '1', 'safetyLine': '1'}),
    'eth-no-wages': ('instruments.csv', {'wage': '0.01', 'amount': '0.01'}),
    'test-payrolls-125': ('test-coins.csv', {}),
    'test-checks-hourly': ('test-coins.csv', {'checkEveryHours': '1'}),
    'test-sold-once': ('test-coins.csv', {'rebalance': False}),
    'test-wages-in-dollars': ('test-coins.csv', {'worstDrop': '1', 'safetyLine': '1'}),
    'test-no-wages': ('test-coins.csv', {'wage': '0.01', 'amount': '0.01'}),
    'test-2017-payrolls-125': ('test-2017-coins.csv', {}),
    'test-2017-checks-hourly': ('test-2017-coins.csv', {'checkEveryHours': '1'}),
    'test-2017-sold-once': ('test-2017-coins.csv', {'rebalance': False}),
    'test-2017-wages-in-dollars': ('test-2017-coins.csv', {'worstDrop': '1', 'safetyLine': '1'}),
    'test-2017-no-wages': ('test-2017-coins.csv', {'wage': '0.01', 'amount': '0.01'}),
}


def money(amount):
    return amount.quantize(SMALLEST, ROUND_HALF_EVEN)


def up(amount, step):
    return (amount / step).to_integral_value(ROUND_CEILING) * step


def down(amount, step):
    return (amount / step).to_integral_value(ROUND_FLOOR) * step


def nearest(amount, step):
    return (amount / step).to_integral_value(ROUND_HALF_EVEN) * step


def cents(amount):
    return str(amount.quantize(CENT, ROUND_HALF_UP))


def clock(time):
    return datetime.fromtimestamp(time / 1000, timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')


def first_of(month, later=0):
    """Midnight of the first day of a month such as 2025-10, or of one that many months later."""
    months = int(month[:4]) * 12 + int(month[5:]) - 1 + later
    return int(datetime(months // 12, months % 12 + 1, 1, tzinfo=timezone.utc).timestamp()) * 1000


def months_from(month, count):
    return [clock(first_of(month, later))[:7] for later in range(count)]


# ---------------------------------------------------------------- prices

def lines(path, sha256):
    """The lines of one price file, which is downloaded unless a copy with the right checksum is already here."""
    local = RAW / path
    content = local.read_bytes() if local.exists() else b''
    if hashlib.sha256(content).hexdigest() != sha256:
        with urllib.request.urlopen('https://data.binance.vision/data/' + path, timeout=60) as answer:
            content = answer.read()
        if hashlib.sha256(content).hexdigest() != sha256:
            raise SystemExit(f'{path} is not the file that these results were made from.')
        local.parent.mkdir(parents=True, exist_ok=True)
        local.write_bytes(content)
    with zipfile.ZipFile(io.BytesIO(content)) as archive:
        rows = archive.read(archive.namelist()[0]).decode().splitlines()
    return [row.split(',') for row in rows if row[:1].isdigit()]


class Prices:
    """The candles of a coin by the time they close."""

    def __init__(self, symbol, months, manifest, sheet):
        self.symbol = symbol
        self.terms = next(row for row in read_csv(ENTRY / sheet) if row['symbol'] == symbol)
        files = [
            (row['path'], row['sha256']) for row in read_csv(ENTRY / manifest)
            if f'/{symbol}/' in row['path'] and any(month in row['path'] for month in months)]
        self.candles, lot = {}, D(self.terms['sizeStep'])
        with ThreadPoolExecutor(6) as pool:
            for rows in pool.map(lambda file: lines(*file), files):
                for row in rows:
                    time = int(row[0])
                    time = time // 1000 if time >= 10 ** 14 else time  # Some files count in microseconds.
                    self.candles[time + HOUR] = (*map(D, row[1:5]), down(D(row[5]), lot))
        self.times = sorted(self.candles)


# ---------------------------------------------------------------- the account

class Account:
    """A cash account at one exchange: dollars, and a coin that is bought and sold for them."""

    def __init__(self, cash, share, terms):
        self.cash, self.coin, self.share = cash, D(0), share
        self.invested = cash  # The dollars, and what the coin beside them has cost.
        self.cost = D(0)  # The average price that was paid for that coin.
        self.tick, self.lot, self.fee = D(terms['priceStep']), D(terms['sizeStep']), D(terms['takerFee'])
        self.price = None
        self.closed = None  # The last candle once it has closed, and nothing while the price moves inside one.
        self.room = D(0)  # What an order may still take of this hour's volume.
        self.order = None  # The order that is still being filled.
        self.orders = []

    def equity(self):
        return money(self.invested) + money(self.coin * (self.price - self.cost))

    def pay(self, amount):
        self.cash -= amount
        self.invested -= amount

    def send(self, time, amount):
        """A market order. An amount above zero buys, one below zero sells."""
        if amount:
            self.order = {'time': time, 'amount': amount, 'left': abs(amount), 'value': D(0), 'fee': D(0)}
            self.orders.append(self.order)
            self.fill()

    def fill(self):
        """Fills as much of the working order as the hour has room for. The rest waits for the next hour."""
        order = self.order
        size = min(order['left'], down(self.room, self.lot))
        if not size:
            return
        price, signed = self.price, size.copy_sign(order['amount'])
        if self.closed:
            _, high, low, close, _ = self.closed
            price = nearest((close + (high if signed > 0 else low)) / 2, self.tick)
        if signed > 0:
            self.cost = (self.cost * self.coin + price * size) / (self.coin + size)
        else:
            self.invested += size * (price - self.cost)
        fee = money(money(size * price) * self.fee)
        self.pay(fee)
        self.cash -= signed * price
        self.coin += signed
        self.room -= size
        order['left'] -= size
        order['value'] += size * price
        order['fee'] += fee
        if not order['left']:
            self.order = None

    def pass_hour(self, candle):
        """Takes the coin through a candle. A working order is filled at every price on the way."""
        start, high, low, close, volume = candle
        self.room = volume * self.share
        if self.order:
            # The extreme that is nearer to the open comes first.
            rises_first = high - start < start - low or (high - start == start - low and close < start)
            path = (start, high, low, close) if rises_first else (start, low, high, close)
            for step, price in enumerate(path):
                if self.order and price != (path[step + 1] if step < 3 else None):
                    self.price, self.closed = price, candle if step == 3 else None
                    self.fill()
        self.price, self.closed = close, candle


# ---------------------------------------------------------------- the rule

def check(account, time, rules, paydays):
    """One check of the guard. paydays are the days on which the wages that are left fall due."""
    cash, price = money(account.cash), account.price
    wage, line, reserve = rules['wage'], rules['safetyLine'], rules['feeReserve']
    wages_left = len(paydays) * wage
    due_soon = paydays[0] <= time + 48 * HOUR
    needed = wage * line if due_soon else D(0)
    if rules['guard']:
        # So much cash that the coin can lose worstDrop and all wages can still be paid.
        cushion = (account.coin * price * (1 - reserve) + cash) / wages_left
        share = (line - cushion * (1 - rules['worstDrop'])) / rules['worstDrop']
        needed = max(min(max(share, D(0)), line) * wages_left, needed)

    short_of = needed - cash
    if short_of > (0 if due_soon or cash < 0 else rules['sellBand'] * wages_left):
        account.send(time, -min(up(short_of / (price * (1 - reserve)), account.lot), account.coin))
    elif rules['guard'] and not due_soon and -short_of > rules['rebuyBand'] * wages_left:
        account.send(time, down(min(-short_of, cash / line) / (price * (1 + reserve)), account.lot))


# ---------------------------------------------------------------- one run

class Run:
    """A treasury from one month on, until its last payday. A coin that has left Binance before is sold at its last price."""

    def __init__(self, rules, prices, month):
        months = int(rules['months'])
        self.end = first_of(month, months)
        self.account = account = Account(rules['startingBalance'], rules['barVolumeShare'], prices.terms)
        self.wages, self.unpaid, self.curve = [], [], []
        paydays = [first_of(month, later) for later in range(1, months + 1)]
        slot, first = None, bisect_left(prices.times, first_of(month) + HOUR)
        times = prices.times[first:bisect_right(prices.times, self.end)]
        if times[0] != first_of(month) + HOUR or (times[-1] != self.end and not prices.terms.get('to')):
            raise SystemExit(f'There are no prices for {prices.symbol} from {month} to {clock(self.end)}.')

        for time in times:
            self.take_wages(time, paydays, rules['amount'])
            if self.wages and self.wages[-1] == time and money(account.cash) < 0:
                self.unpaid.append(time)
            account.pass_hour(prices.candles[time])
            this_slot = time // (rules['checkEveryHours'] * HOUR)
            if time == times[0]:
                account.send(time, down(account.cash * rules['openingShare'] / account.price, account.lot))
            elif slot != this_slot and not account.order:
                slot = this_slot
                if paydays:
                    check(account, time, rules, paydays)
                    # Without rebalancing the first check is the only one of the guard. The later ones only raise the next wage.
                    rules = {**rules, 'guard': rules['guard'] and rules['rebalance']}
            self.curve.append((time, account.equity()))
        self.take_wages(self.end, paydays, rules['amount'])
        self.close()

    def take_wages(self, time, paydays, amount):
        while paydays and paydays[0] <= time:
            paydays.pop(0)
            self.account.pay(amount)
            self.wages.append(time)

    def close(self):
        """Sells the coin that is left in the last hour. If its volume is too small, all of it counts at the last price."""
        account = self.account
        account.order = None
        self.is_open = account.coin > down(account.room, account.lot)
        if not self.is_open:
            account.send(self.end, -account.coin)
        if self.curve[-1][0] == self.end:
            self.curve.pop()
        self.curve.append((self.end, account.equity()))

    def deepest_fall(self, peak, wage=D(0)):
        """The deepest fall from a peak in percent. With a wage, everything that has been paid out until then is counted back in."""
        deepest, paid = D(0), 0
        for time, equity in self.curve:
            while paid < len(self.wages) and self.wages[paid] <= time:
                paid += 1
            worth = equity + paid * wage
            peak = max(peak, worth)
            if peak - worth > deepest * peak:
                deepest = (peak - worth) / peak
        return deepest * 100

    def table_row(self, rules):
        """The columns of a table that come after the coin, the month and the setting."""
        below = self.unpaid[:1] + [time for time, equity in self.curve if equity < 0][:1]
        sales = [order for order in self.account.orders if order['amount'] < 0 and order['time'] < self.end]
        return [
            '',
            clock(min(below)) if below else '',
            cents(self.curve[-1][1]),
            str(len(self.account.orders)),
            '0',
            str(len(sales)),
            '0',
            '0.00',
            cents(-rules['amount'] * len(self.wages)),
            cents(self.deepest_fall(rules['startingBalance'])),
            cents(self.deepest_fall(rules['startingBalance'], rules['amount'])),
            'yes' if self.is_open else '',
            '',
        ]


# ---------------------------------------------------------------- the comparison

def read_csv(path):
    with open(path, encoding='utf-8') as file:
        return list(csv.DictReader(file))


def read_rules(folder, changes):
    """The settings of a backtest.json in one place, under the names they have there."""
    config = json.loads((folder / 'backtest.json').read_text(encoding='utf-8'), parse_float=D, parse_int=D)
    venue = config['venues'][0]
    rules = {**venue, **venue['modules'][0]['parameters'], **config['strategies'][0]['payload'], **changes}
    rules['startingBalance'] = venue['startingBalances'][0].split()[0]
    for name in ('startingBalance', 'amount', 'wage', 'months', 'worstDrop', 'safetyLine', 'checkEveryHours'):
        rules[name] = D(rules[name])
    return rules, rules['bars'].split('/')[2], config['start'][:7]


def plain(number):
    return f'{D(str(number)).normalize():f}'


def worked_out(run, rules):
    """What this file finds for a run, one fact a line."""
    for order in run.account.orders:
        side, asked = 'buy' if order['amount'] > 0 else 'sell', abs(order['amount'])
        filled = f"{plain(asked - order['left'])} for {money(order['value'])}, fee {order['fee']}"
        yield f"order {clock(order['time'])} {side} {plain(asked)}, filled {filled}"
    yield from (f"wage {clock(time)} {money(-rules['amount'])}" for time in run.wages)
    yield from (f'equity {clock(time)} {equity}' for time, equity in run.curve)
    fees = sum((order['fee'] for order in run.account.orders), D(0))
    yield f"from {money(rules['startingBalance'])} to {run.curve[-1][1]}, {len(run.account.orders)} orders, fees {money(fees)}"
    yield f"maximum drawdown {run.deepest_fall(rules['startingBalance']):.8f}%"


def submitted(result):
    """What a result.json says about the same things, in the same words."""
    def when(row, name='timestamp'):
        return clock(row[name] // 1_000_000)

    for row in result['orders']:
        value, fee = row['executedQuoteNotional'].split()[0], row['quoteCommission'].split()[0]
        filled = f"{plain(row['filledQuantity'])} for {value}, fee {fee}"
        yield f"order {when(row, 'createdTime')} {row['side']} {plain(row['quantity'])}, filled {filled}"
    yield from (f"wage {when(row)} {money(D(row['amount']))}" for row in result['moduleCharges'])
    yield from (f"equity {when(row)} {money(D(row['equity']))}" for row in result['equityCurves']['USDT'])
    total = result['currencies'][0]
    start, end, fees = (money(D(total[name])) for name in ('startingBalance', 'endingBalance', 'totalCommissions'))
    yield f"from {start} to {end}, {result['totalOrders']} orders, fees {fees}"
    yield f"maximum drawdown {total['maxDrawdownPercent']:.8f}%"


def check_result(folder):
    rules, symbol, month = read_rules(folder, {})
    prices = Prices(symbol, months_from(month, int(rules['months'])), 'checksums.csv', 'instruments.csv')
    here = list(worked_out(Run(rules, prices, month), rules))
    there = list(submitted(json.loads((folder / 'result.json').read_text(encoding='utf-8'), parse_float=D)))
    return [pair for pair in zip_longest(here, there) if pair[0] != pair[1]], f'{len(there):,} facts'


def check_table(name, coin):
    sheet, changes = TABLES[name]
    rules, _, _ = read_rules(ENTRY, changes)
    rows = [row for row in read_csv(ENTRY / f'tables/{name}.csv') if row['coin'] == coin]
    first, last = min(row['opened'] for row in rows), max(row['opened'] for row in rows)
    months = months_from(first, (first_of(last) - first_of(first)) // (28 * 24 * HOUR) + int(rules['months']))
    prices = Prices(coin + 'USDT', months, 'tables/checksums.csv', sheet)
    wrong = []
    for row in rows:
        settings = {**rules, 'guard': row['setting'] == 'guard'}
        there = list(row.values())
        here = there[:3] + Run(settings, prices, row['opened']).table_row(settings)
        if here != there:
            wrong.append((','.join(here), ','.join(there)))
    return wrong, f'{len(rows):,} rows'


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--tables', nargs='*', metavar='COIN', help='check the tables, for all coins or for these')
    coins = parser.parse_args().tables
    checks = {}
    if coins is None:
        for folder in (ENTRY, *sorted((ENTRY / 'compare').iterdir())):
            checks[(folder / 'result.json').relative_to(ENTRY).as_posix()] = (check_result, folder)
    else:
        for name in sorted(path.stem for path in (ENTRY / 'tables').glob('*.csv')):
            if name not in ('checksums', 'volume-2020-01') and not name.endswith('-summary'):
                for coin in dict.fromkeys(row['coin'] for row in read_csv(ENTRY / f'tables/{name}.csv')):
                    if not coins or coin in coins:
                        checks[f'tables/{name}.csv {coin}'] = (check_table, name, coin)

    all_match = True
    with ProcessPoolExecutor() as pool:
        for title, answer in [(title, pool.submit(*check)) for title, check in checks.items()]:
            wrong, size = answer.result()
            print(f'{title:<45} {len(wrong)} of {size} differ' if wrong else f'{title:<45} match ({size})', flush=True)
            for here, there in wrong[:1]:
                print(f'  here: {here}\n  file: {there}', flush=True)
            all_match = all_match and not wrong
    return 0 if all_match else 2


if __name__ == '__main__':
    sys.exit(main())
