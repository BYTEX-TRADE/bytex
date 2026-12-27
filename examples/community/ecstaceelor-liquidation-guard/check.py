"""Works out every trade a second time and compares the money left with what the Engine reports. Then prints the results.

It shares no code with the strategy or the Engine: from the candles and funding rates alone it simulates the exchange, the
fees, the liquidations and the rules of RULES.md, trade by trade.

    python check.py <work-directory> <config.json> ... [--table <file.csv>]

With --table it also writes one line for every trade. Only the Python standard library is used.
"""
import bisect
import csv
import datetime
import json
import pathlib
import statistics
import sys
from decimal import ROUND_DOWN, Decimal

HOUR, DAY = 3_600_000, 86_400_000
STEP, FEE, MAINTENANCE, VOLUME_SHARE, START = Decimal("0.001"), Decimal("0.0005"), Decimal("0.01"), Decimal("0.1"), Decimal(10000)


def milliseconds(text):
    return int(datetime.datetime.fromisoformat(text.replace("Z", "+00:00")).timestamp() * 1000)


class Market:
    def __init__(self, work, pair):
        with (work / "candles" / f"{pair}.csv").open() as file:
            rows = csv.reader(file)
            next(rows)
            self.candles = [(int(r[0]), *map(Decimal, r[1:6])) for r in rows]
        with (work / "funding" / f"{pair}.csv").open() as file:
            self.funding = [(int(t), Decimal(rate)) for t, rate in csv.reader(file)]
        self.times, self.charged = [c[0] for c in self.candles], [f[0] for f in self.funding]
        self.tick = Decimal(1).scaleb(-(4 if pair == "SOLUSDT" else 2))


class Account:
    """One account at the exchange. `cash` falls by what a purchase costs and rises by what a sale brings in."""

    def __init__(self, tick):
        self.cash, self.held, self.tick = START, Decimal(0), tick
        self.waiting, self.forced = Decimal(0), Decimal(0)  # still to buy (+) or sell (-), and what the exchange still has to close
        self.liquidations = self.sales = 0
        self.fees = self.funding = Decimal(0)

    def worth(self, price):
        return self.cash + self.held * price

    def trade(self, wanted, price, budget):
        """Fills what the hour's volume allows. Returns what is left to fill and what is left of the budget."""
        size = min(abs(wanted), budget).quantize(STEP, ROUND_DOWN)
        signed = size if wanted > 0 else -size
        self.held += signed
        self.cash -= signed * price + size * price * FEE
        self.fees += size * price * FEE
        return wanted - signed, budget - size

    def at_close(self, side, candle):
        _, _, high, low, close, _ = candle
        price = close + ((high if side > 0 else low) - close) / 2
        return (price / self.tick).to_integral_value(rounding="ROUND_HALF_EVEN") * self.tick

    def check_margin(self, price, fill_price, budget):
        if self.held > 0 and not self.forced and self.worth(price) < MAINTENANCE * self.held * price:
            self.liquidations += 1
            self.waiting = Decimal(0)
            self.forced, budget = self.trade(-self.held, fill_price, budget)
        return budget

    def pay_funding(self, price, rate):
        payment = self.held * price * rate
        self.cash -= payment
        self.funding += payment
        if payment > 0:
            self.check_margin(price, price, Decimal(10**9))

    def candle(self, candle):
        _, opened, high, low, close, volume = candle
        budget = volume * VOLUME_SHARE
        high_first = high - opened < opened - low or (high - opened == opened - low and close < opened)
        path = [opened, high, low, close] if high_first else [opened, low, high, close]
        path = [p for i, p in enumerate(path) if i == 0 or p != path[i - 1]]
        for i, price in enumerate(path):
            last = i == len(path) - 1
            if self.forced:
                self.forced, budget = self.trade(self.forced, self.at_close(-1, candle) if last else price, budget)
            if self.waiting:
                self.waiting, budget = self.trade(self.waiting, self.at_close(self.waiting, candle) if last else price, budget)
            budget = self.check_margin(price, self.at_close(-1, candle) if last else price, budget)
        return budget


def simulate(market, start, end, rules):
    """Follows RULES.md from one midnight to another."""
    protection, leverage = rules["protection"], Decimal(str(rules["leverage"]))
    safe, share = Decimal(str(rules["safeDays"])), Decimal(str(rules["sellShare"]))
    account, ranges, day, ends = Account(market.tick), [], [], None
    funding = bisect.bisect_left(market.charged, start)
    for i in range(bisect.bisect_left(market.times, start), bisect.bisect_right(market.times, end)):
        candle = market.candles[i]
        now, close = candle[0], candle[4]
        while funding < len(market.funding) and market.funding[funding][0] < now:
            account.pay_funding(market.candles[i - 1][4], market.funding[funding][1])
            funding += 1
        budget = account.candle(candle)

        day.append(candle)
        if now % DAY == 0:
            if len(day) == 24:
                ranges = [*ranges, (max(c[2] for c in day) - min(c[3] for c in day)) / close][-rules["averageDays"]:]
            day = []
        if account.waiting or account.forced:
            continue
        if ends is not None and now >= ends:
            ends = None
            if account.held > 0:
                account.waiting, budget = account.trade(-account.held, account.at_close(-1, candle), budget)
            continue
        if ends is None:
            size = (account.worth(close) * leverage / close).quantize(STEP, ROUND_DOWN)
            if len(ranges) == rules["averageDays"] and size > 0:
                ends = now + rules["tradeDays"] * DAY
                account.waiting, budget = account.trade(size, account.at_close(1, candle), budget)
                account.check_margin(close, account.at_close(-1, candle), budget)
            continue
        if account.held <= 0 or protection == "none":
            continue
        liquidation = (account.held * close - account.worth(close)) / (account.held * (1 - MAINTENANCE))
        if 1 - liquidation / close < safe * sum(ranges) / len(ranges):
            part = account.held if protection == "stop" else (account.held * share).quantize(STEP, ROUND_DOWN)
            if part > 0:
                account.sales += 1
                account.waiting, budget = account.trade(-part, account.at_close(-1, candle), budget)
    # Funding is still charged after the last candle if candles are missing at the end.
    price = market.candles[bisect.bisect_right(market.times, end) - 1][4]
    for _, rate in market.funding[funding:bisect.bisect_right(market.charged, end)]:
        account.pay_funding(price, rate)
    return account, account.worth(price)


def runs(config):
    """Every run of a configuration file: (where its report is, pair, label, start, end, rules)."""
    if isinstance(config, list) or "run" not in config:
        for run in config if isinstance(config, list) else [config]:
            rules = run["strategies"][0]["payload"]
            yield run, rules["marketKey"].rsplit("/", 1)[1], None, run["start"], run["end"], rules
        return
    for key in config["instruments"]:
        for period in config["periods"]:
            for point in config["parameterSets"]:
                yield config["run"], key.rsplit("/", 1)[1], period["label"], period["start"], period["end"], {**config["run"]["strategies"][0]["payload"], **point["values"]}


def reported(config, index):
    """The money left and the number of liquidations in the Engine's own result."""
    name = config["engine"]["runId"] + (f"-{index:03d}" if index is not None else "")
    result = json.loads((pathlib.Path(config["outputDirectory"]) / name / "result.json").read_text(), parse_float=Decimal)
    return name, Decimal(result["equityCurves"]["USDT"][-1]["equity"]), len(result["liquidations"])


def main(work, *arguments):
    configs = list(arguments)
    table = configs.pop(configs.index("--table") + 1) if "--table" in configs else None
    configs = [c for c in configs if c != "--table"]
    markets, methods, wrong, total = {}, {}, 0, 0
    for path in configs:
        config = json.loads(pathlib.Path(path).read_text())
        for index, (run, pair, label, start, end, rules) in enumerate(runs(config)):
            if pair not in markets:
                markets[pair] = Market(work, pair)
            account, left = simulate(markets[pair], milliseconds(start), milliseconds(end), rules)
            name, engine_left, engine_liquidations = reported(run, index if label else None)
            total += 1
            if abs(left - engine_left) > Decimal("0.01") or account.liquidations != engine_liquidations:
                wrong += 1
                if wrong <= 20:
                    print(f"{name} {pair} {label}: worked out {left:.4f} with {account.liquidations} liquidations, the Engine reports {engine_left:.4f} with {engine_liquidations}")
            method = tuple(str(rules[k]) for k in ("protection", "leverage", "safeDays", "sellShare"))
            # An exchange does not collect a debt from an account it has closed, so nothing counts as less than zero.
            methods.setdefault(method, []).append((pair, label or name, max(engine_left, Decimal(0)), engine_liquidations, account))
    print(f"{total} runs worked out twice, {wrong} differ by more than 0.01 USDT\n")
    print("protection leverage days share | trades liquidated |  average   middle    worst | sales  funding     fees")
    for method, rows in methods.items():
        for pair in ["all", *sorted({r[0] for r in rows})]:
            chosen = [r for r in rows if pair in ("all", r[0])]
            left, n = [r[2] for r in chosen], len(chosen)
            print(f"{method[0]:>10} {method[1]:>8} {method[2]:>4} {method[3]:>5} | {pair:>8} {n:4d} {sum(r[3] > 0 for r in chosen):4d} | {sum(left) / n:8.0f} {statistics.median(left):8.0f} {min(left):8.0f}"
                  f" | {sum(r[4].sales for r in chosen) / n:5.1f} {sum(r[4].funding for r in chosen) / n:8.0f} {sum(r[4].fees for r in chosen) / n:8.0f}")
    if table:
        with open(table, "w", newline="\n") as out:
            out.write("pair,start,protection,leverage,safe_days,sell_share,usdt_left,liquidations,protective_sales\n")
            for method, rows in methods.items():
                for pair, label, left, liquidations, account in rows:
                    out.write(",".join([pair, label, *method, f"{left:.2f}", str(liquidations), str(account.sales)]) + "\n")
    return 1 if wrong else 0


if __name__ == "__main__":
    if len(sys.argv) < 3:
        raise SystemExit(__doc__)
    sys.exit(main(pathlib.Path(sys.argv[1]), *sys.argv[2:]))
