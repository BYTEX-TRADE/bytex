#!/usr/bin/env python3
"""Works out the results of this entry a second time, without the Engine and without .NET.

    python3 check.py                 result.json and the five results in compare/
    python3 check.py --tables        every row of every table, for all coins (63 MB of prices)
    python3 check.py --tables BTC    only the rows of these coins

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
from bisect import bisect_left
from collections import deque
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
PERP, SPOT, FUNDING = range(3)  # What happens at the same moment happens in this order.

# Where the coins of a table come from, and what it changes in backtest.json.
TABLES = {
    'loans': ('instruments.csv', {}),
    'loans-close-only': ('instruments.csv', {'barExecution': 'closeOnly'}),
    'no-loan': ('instruments.csv', {'openingLtv': '0', 'amount': '0'}),
    'sell-coin': ('instruments.csv', {'maxFundingPerDay': '0'}),
    'sol-no-funding-limit': ('instruments.csv', {'maxFundingPerDay': '1'}),
    'btc-leverage-5': ('instruments.csv', {'defaultLeverage': '5'}),
    'btc-worst-drop-40': ('instruments.csv', {'worstDrop': '0.40'}),
    'btc-worst-drop-60': ('instruments.csv', {'worstDrop': '0.60'}),
    'btc-stand-in': ('stand-in-coins.csv', {}),
    'btc-short-pays': ('short-pays-coins.csv', {}),
    'test-2017-loans': ('test-2017-coins.csv', {}),
    'test-2017-loans-close-only': ('test-2017-coins.csv', {'barExecution': 'closeOnly'}),
    'test-2017-sell-coin': ('test-2017-coins.csv', {'maxFundingPerDay': '0'}),
    'test-2017-no-loan': ('test-2017-coins.csv', {'openingLtv': '0', 'amount': '0'}),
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
    """The candles of a coin and of its contract by the time they close, and the funding rates."""

    def __init__(self, symbol, months, manifest, sheet):
        rows = [row for row in read_csv(ENTRY / sheet) if row['symbol'] == symbol]
        self.symbol = symbol
        self.terms = terms = {PERP if row['market'] == 'perp' else SPOT: row for row in rows}
        stand_in = terms[PERP].get('funding')
        files = [
            (row['path'], row['sha256']) for row in read_csv(ENTRY / manifest)
            if f'/{symbol}/' in row['path'] and any(month in row['path'] for month in months)
            and not (stand_in and row['path'].startswith('futures'))]
        self.candles, events = ({}, {}), []
        with ThreadPoolExecutor(6) as pool:
            for (path, _), rows in zip(files, pool.map(lambda file: lines(*file), files)):
                for row in rows:
                    time = int(row[0])
                    time = time // 1000 if time >= 10 ** 14 else time  # Some files count in microseconds.
                    if 'fundingRate' in path:
                        events.append((time, FUNDING, D(row[2])))
                    else:
                        market = SPOT if path.startswith('spot') else PERP
                        self.candles[market][time + HOUR] = (*map(D, row[1:5]), down(D(row[5]), D(terms[market]['sizeStep'])))
        if stand_in:
            # A contract without prices of its own trades at those of the coin, and has the same funding rate every eight hours.
            for time, (*prices, volume) in self.candles[SPOT].items():
                self.candles[PERP][time] = (*prices, down(volume, D(terms[PERP]['sizeStep'])))
            events = [(time, FUNDING, D(stand_in)) for time in range(first_of(months[0]), max(self.candles[SPOT]), 8 * HOUR)]
        events += [(time, market, None) for market in (PERP, SPOT) for time in self.candles[market]]
        self.events = sorted(events, key=lambda event: event[:2])


# ---------------------------------------------------------------- the account

class Market:
    """What the account holds in one market. A short is a quantity below zero."""

    def __init__(self, name, terms, candles):
        self.name, self.candles = name, candles
        self.tick, self.lot = D(terms['priceStep']), D(terms['sizeStep'])
        self.fee, self.margin, self.keep = D(terms['takerFee']), D(terms['marginInit']), D(terms['marginMaint'])
        self.held = self.cost = D(0)
        self.price = None
        self.closed = None  # The last candle once it has closed, and nothing while the price moves inside one.
        self.room = D(0)  # What an order may still take of this hour's volume.
        self.order = None  # The order that is still being filled.


class Account:
    """A margin account at one exchange, which is also the lender."""

    def __init__(self, balance, leverage, share, prices):
        self.balance, self.leverage, self.share = balance, leverage, share
        self.perp = Market('perp', prices.terms[PERP], prices.candles[PERP])
        self.coin = Market('coin', prices.terms[SPOT], prices.candles[SPOT])
        self.markets = (self.coin, self.perp)
        self.orders, self.calls = [], []

    def equity(self):
        worth = money(self.balance)
        for market in self.markets:
            if market.held:
                worth += money(market.held * (market.price - market.cost))
        return worth

    def free(self):
        """The money that no position ties up. A loss on paper is taken off, and a profit on paper does not count."""
        tied = D(0)
        for market in self.markets:
            size = money(abs(market.held) * nearest(market.cost, market.tick))
            tied += money(max(size / self.leverage, size * market.margin))
        return min(money(self.balance), self.equity()) - tied

    def send(self, time, market, amount, by):
        """A market order. An amount above zero buys, one below zero sells."""
        if amount:
            market.order = {
                'time': time, 'market': market.name, 'amount': amount, 'by': by,
                'left': abs(amount), 'value': D(0), 'fee': D(0)}
            self.orders.append(market.order)
            self.fill(market)

    def fill(self, market):
        """Fills as much of the working order as the hour has room for. The rest waits for the next hour."""
        order = market.order
        size = min(order['left'], down(market.room, market.lot))
        if not size:
            return
        price, signed = market.price, size.copy_sign(order['amount'])
        if market.closed:
            _, high, low, close, _ = market.closed
            price = nearest((close + (high if signed > 0 else low)) / 2, market.tick)
        if market.held * signed < 0:
            self.balance -= signed * (price - market.cost)
        else:
            market.cost = (market.cost * abs(market.held) + price * size) / (abs(market.held) + size)
        fee = money(money(size * price) * market.fee)
        self.balance -= fee
        market.held += signed
        market.room -= size
        order['left'] -= size
        order['value'] += size * price
        order['fee'] += fee
        if not order['left']:
            market.order = None

    def is_short_of_margin(self):
        spare = self.balance
        for market in self.markets:
            if market.held:
                must_keep = money(money(abs(market.held) * market.price) * market.keep)
                spare += market.held * (market.price - market.cost) - must_keep
        return spare < 0

    def call_margin(self, time):
        """The lender closes everything as soon as the account is worth less than it has to keep."""
        if self.is_short_of_margin():
            for market in self.markets:
                if market.order and market.order['by'] != 'lender':
                    market.order = None
            for market in self.markets:
                if market.held and not market.order:
                    self.calls.append((time, market.name, market.held))
                    self.send(time, market, -market.held, 'lender')

    def pass_hour(self, time, market, only_close):
        """Takes one market through a candle. At every price a working order is filled first, and then the lender looks."""
        candle = market.candles[time]
        start, high, low, close, volume = candle
        market.room = volume * self.share
        # The extreme that is nearer to the open comes first.
        rises_first = high - start < start - low or (high - start == start - low and close < start)
        path = (start, high, low, close) if rises_first else (start, low, high, close)
        path = path[3:] if only_close else path
        # Coin is worth least at the low and a short at the high. If that is still enough, the lender does nothing in this hour.
        market.price, market.closed = close if only_close else low if market.held > 0 else high, None
        if market.order or self.is_short_of_margin():
            for step, price in enumerate(path):
                if price == (path[step + 1] if step + 1 < len(path) else None):
                    continue
                market.price, market.closed = price, candle if step + 1 == len(path) else None
                if market.order:
                    self.fill(market)
                self.call_margin(time)
        market.price, market.closed = close, candle


# ---------------------------------------------------------------- the rule

def check(account, time, rules, funding):
    """One check of the guard. funding is what a short was paid over the last 24 hours, as a share of its value."""
    coin, perp = account.coin, account.perp
    held, short = coin.held, -perp.held
    fall, line, limit = rules['worstDrop'], rules['safetyLine'], 1 - coin.keep
    value = held * coin.price
    owed = value - account.equity()
    floor = owed / limit
    # Coin is sold instead when shorts are switched off, when one costs too much, and when even one on the whole coin is not enough.
    no_short = rules['maxFundingPerDay'] == 0 or -funding > rules['maxFundingPerDay'] or (owed > 0 and value < line * floor)

    wanted = D(0)
    if owed > 0 and not no_short:
        hedge = min(max((line - value / floor * (1 - fall)) / fall, D(0)), line)
        wanted = min(hedge * floor / perp.price, held)

    gap, trade, no_margin = wanted - short, D(0), False
    if gap > 0 and gap * perp.price > rules['addBand'] * floor:
        more = max(min(up(gap, perp.lot), down(held, perp.lot) - short), D(0))
        no_margin = more > 0 and account.free() < 2 * more * perp.price * max(1 / account.leverage, perp.margin)
        trade = D(0) if no_margin else -more
    elif short > 0 and (no_short or owed <= 0 or not held):
        trade = short
    elif short > 0 and -gap * perp.price > rules['trimBand'] * floor:
        trade = short if not wanted else down(-gap, perp.lot)

    sale = D(0)
    if owed > 0 and (no_short or no_margin):
        # Repaying a dollar lowers the floor by more than a dollar. This is the sale after which the fall is survived again.
        kept = (short - max(trade, D(0))) * perp.price
        repay = min(max((line * floor - value * (1 - fall) - kept * fall) / (line / limit - (1 - fall)), D(0)), value)
        if repay > rules['addBand'] * floor:
            sale = min(up(repay / coin.price, coin.lot), held)

    account.send(time, perp, trade, 'rule')
    account.send(time, coin, -sale, 'rule')


# ---------------------------------------------------------------- one run

class Run:
    """A loan from one month on, for as many months as backtest.json has."""

    def __init__(self, rules, prices, month):
        months = int(rules['months'])
        self.start, self.end = first_of(month) + HOUR, first_of(month, months)
        self.account = account = Account(rules['startingBalance'], rules['defaultLeverage'], rules['barVolumeShare'], prices)
        self.funding, self.charges, self.curve = [], [], []
        due = [first_of(month, later) for later in range(1, months + 1)]
        coin, perp, only_close = account.coin, account.perp, rules['barExecution'] == 'closeOnly'
        slot, last_day, has_bought = None, deque(), False
        # A payment at the very end is in the file of the next month, so no run counts it.
        first, stop = bisect_left(prices.events, (self.start,)), bisect_left(prices.events, (self.end, FUNDING))
        if self.start not in coin.candles or self.end not in coin.candles:
            raise SystemExit(f'There are no prices for {prices.symbol} from {clock(self.start)} to {clock(self.end)}.')

        for place in range(first, stop):
            time, kind, rate = prices.events[place]
            while due and time >= due[0]:
                due.pop(0)
                if rules['amount'] and (coin.held or perp.held):
                    account.balance -= rules['amount']
                    self.charges.append((time, -rules['amount']))
                    account.call_margin(time)
            if kind == FUNDING:
                last_day.append((time, rate))
                if perp.held and rate:
                    payment = money(-perp.held * perp.price * rate)
                    account.balance += payment
                    self.funding.append((time, payment))
                    if payment < 0:
                        account.call_margin(time)
            else:
                account.pass_hour(time, coin if kind == SPOT else perp, only_close)
            if kind == SPOT and time in perp.candles:
                this_slot = time // (rules['checkEveryHours'] * HOUR)
                if not has_bought:
                    has_bought = True
                    value = money(account.balance) / (1 - rules['openingLtv'])
                    account.send(time, coin, down(value / coin.price, coin.lot), 'rule')
                elif rules['guard'] and slot != this_slot and not coin.order and not perp.order:
                    slot = this_slot
                    while last_day and last_day[0][0] <= time - 24 * HOUR:
                        last_day.popleft()
                    check(account, time, rules, sum(rate for _, rate in last_day))
            if place + 1 == stop or prices.events[place + 1][0] != time:
                self.curve.append((time, account.equity()))
        self.close()

    def close(self):
        """Sells the coin and buys the short back in the last hour. If its volume is too small, all of it counts at the last price."""
        account = self.account
        self.is_open = any(abs(market.held) > down(market.room, market.lot) for market in account.markets)
        for market in account.markets:
            market.order = None
            if not self.is_open:
                account.send(self.end, market, -market.held, 'end')
        self.curve[-1] = (self.end, account.equity())

    def deepest_fall(self, peak):
        deepest = D(0)
        for _, equity in self.curve:
            peak = max(peak, equity)
            if peak - equity > deepest * peak:
                deepest = (peak - equity) / peak
        return deepest * 100

    def table_row(self, rules):
        """The columns of a table that come after the coin, the month and the setting."""
        called = self.account.calls[0][0] if self.account.calls else None
        decided = [(order['market'], order['amount'] > 0) for order in self.account.orders if order['time'] < (called or self.end)]
        return [
            clock(called) if called else '',
            next((clock(time) for time, equity in self.curve if equity < 0), ''),
            cents(self.curve[-1][1]),
            str(len(self.account.orders)),
            str(decided.count(('perp', True))),
            str(decided.count(('coin', False))),
            '0',
            cents(sum((amount for _, amount in self.funding), D(0))),
            cents(sum((amount for _, amount in self.charges), D(0))),
            cents(self.deepest_fall(rules['startingBalance'])),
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
    for name in ('startingBalance', 'amount', 'months', 'openingLtv', 'worstDrop', 'maxFundingPerDay', 'defaultLeverage'):
        rules[name] = D(rules[name])
    return rules, rules['spotBars'].split('/')[2], config['start'][:7]


def plain(number):
    return f'{D(str(number)).normalize():f}'


def worked_out(run, rules):
    """What this file finds for a run, one fact a line."""
    for order in run.account.orders:
        side, asked = 'buy' if order['amount'] > 0 else 'sell', abs(order['amount'])
        filled = f"{plain(asked - order['left'])} for {money(order['value'])}, fee {order['fee']}"
        yield f"order {clock(order['time'])} {side} {plain(asked)} {order['market']}, filled {filled}"
    yield from (f'funding {clock(time)} {amount}' for time, amount in run.funding)
    yield from (f'interest {clock(time)} {money(amount)}' for time, amount in run.charges)
    yield from (f'liquidation {clock(time)} {plain(held)} {market}' for time, market, held in run.account.calls)
    yield from (f'equity {clock(time)} {equity}' for time, equity in run.curve)
    fees = sum((order['fee'] for order in run.account.orders), D(0))
    yield f"from {money(rules['startingBalance'])} to {run.curve[-1][1]}, {len(run.account.orders)} orders, fees {money(fees)}"
    yield f"maximum drawdown {run.deepest_fall(rules['startingBalance']):.8f}%"


def submitted(result):
    """What a result.json says about the same things, in the same words."""
    def when(row, name='timestamp'):
        return clock(row[name] // 1_000_000)

    def market(row):
        return 'perp' if row['marketKey'].endswith('-PERP') else 'coin'

    for row in result['orders']:
        value, fee = row['executedQuoteNotional'].split()[0], row['quoteCommission'].split()[0]
        filled = f"{plain(row['filledQuantity'])} for {value}, fee {fee}"
        yield f"order {when(row, 'createdTime')} {row['side']} {plain(row['quantity'])} {market(row)}, filled {filled}"
    yield from (f"funding {when(row)} {money(D(row['amount']))}" for row in result['funding'])
    yield from (f"interest {when(row)} {money(D(row['amount']))}" for row in result['moduleCharges'])
    yield from (f"liquidation {when(row)} {plain(row['quantity'])} {market(row)}" for row in result['liquidations'])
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
            if name != 'checksums' and not name.endswith('-summary'):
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
