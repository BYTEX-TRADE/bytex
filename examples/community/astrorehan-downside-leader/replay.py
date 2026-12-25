"""Replay the submitted configuration and its controls through the BYTEX CLI."""
import csv
from datetime import datetime, timezone
from decimal import Decimal as D
import json
from pathlib import Path
import subprocess

HERE = Path(__file__).resolve().parent
ENGINE = HERE.parents[2]
WORK = HERE / "obj"
BIN = "bin/Release/net10.0"
HOUR = 3_600_000
DAY = 24 * HOUR
UNIT = D("1e-8")
FEE = D(".001")
SYMBOLS = ("BTCUSDT", "ETHUSDT")


def report(path):
    doc = json.loads(path.read_text(), parse_float=D)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        doc.pop(key)
    assert not doc["faultedStrategies"] and doc["trades"]["openPositions"] == 0
    return doc


def account(doc):
    return next(c for c in doc["currencies"] if c["currency"] == "USDT")


def feeds():
    data = []
    for symbol in SYMBOLS:
        with (WORK / (symbol + ".csv")).open() as f:
            data.append({int(t): (D(h), D(l), D(c), D(v)) for t, o, h, l, c, v in csv.reader(f)})
    assert data[0].keys() == data[1].keys()
    return data


def votes(a, b, bars, t):
    a_ratio, b_ratio = a[-1] / a[0], b[-1] / b[0]
    bad_pair = a_ratio * b_ratio <= 1
    exits = (a_ratio <= 1 or bad_pair, b_ratio <= 1 or bad_pair)
    if min(a_ratio, b_ratio) <= 1:
        return (None, None), exits
    moves = [(a[k] / a[k-1] - 1, b[k] / b[k-1] - 1) for k in range(1, len(a))]
    worst = sorted(moves, key=sum)[:len(moves)//5]
    return tuple(sum(r) for r in zip(*worst)), exits


def schedule(config, bars):
    payload = config["strategies"][0]["payload"]
    def stamp(s):
        return int(datetime.fromisoformat(s).timestamp()) * 1000

    start, end = stamp(payload["start"]), stamp(payload["end"])
    days = [t for t in bars[0] if t % DAY == 0 and stamp(config["start"]) <= t < end]
    span = payload["window"]
    lag = payload["lagHours"] * HOUR
    prices = [[s[t][2] for t in days] for s in bars]
    held = None
    for k in range(span, len(days)):
        t = days[k]
        a, b = [series[k-span:k+1] for series in prices]
        scores, exits = votes(a, b, bars, t)
        winner = max((i for i in (0, 1) if scores[i] is not None), key=scores.__getitem__, default=None)
        if t < start or t + lag >= end:
            continue
        if held is None:
            if winner is not None:
                held, entry, high = winner, t + lag, prices[winner][k]
        else:
            price = prices[held][k]
            high = max(high, price)
            if exits[held] or price <= high * (1 - D(str(payload["trail"]))):
                yield held, entry, t + lag
                held = None
    if held is not None:
        yield held, entry, end


def ledger(trades, bars):
    cash = D(10000)
    fills = []
    for index, entry, exit_time in trades:
        symbol = SYMBOLS[index]
        step = D(".00001") if index == 0 else D(".0001")
        for t in (entry, exit_time):
            high, low, mark, volume = bars[index][t]
            buy = t == entry
            if buy:
                size = (cash / 2 / mark // step) * step
            assert size * mark >= 5 and size * 10 <= volume
            price = ((mark + (high if buy else low)) / 2).quantize(D(".01"))
            notional = size * price
            fee = (notional * FEE).quantize(UNIT)
            cash += (-notional if buy else notional) - fee
            fills.append((t * 10**6, symbol, "buy" if buy else "sell", size, price, fee))
    return cash, fills


def check_equity(doc, bars, fills):
    cash, qty = D(10000), D(0)
    changes = {fill[0]: fill[1:] for fill in fills}
    assert len(changes) == len(fills)
    curve = doc["equityCurves"]["USDT"]
    assert len(curve) == 19176
    for i, mark in enumerate(curve):
        t = mark["timestamp"]
        assert t == (1727049600000 + (i + 1) * HOUR) * 10**6
        if t in changes:
            symbol, side, units, px, fee = changes[t]
            qty += units if side == "buy" else -units
            cash += units * px * (-1 if side == "buy" else 1) - fee
        equity = cash if not qty else cash + qty * bars[SYMBOLS.index(symbol)][t // 10**6][2]
        assert abs(mark["equity"] - equity) <= UNIT, (t, equity, mark)
    assert not qty and cash == account(doc)["endingBalance"]


def trade_table(fills):
    def utc(ts):
        return datetime.fromtimestamp(ts // 10**9, timezone.utc).strftime("%Y-%m-%dT%H:%MZ")

    path = WORK / "trades.csv"
    with path.open("w", newline="") as f:
        writer = csv.writer(f, lineterminator="\n")
        writer.writerow(["market", "entry_utc", "exit_utc", "quantity", "entry_px", "exit_px", "fees_usdt", "net_usdt"])
        for buy, sell in zip(fills[::2], fills[1::2]):
            fees = buy[5] + sell[5]
            pnl = buy[3] * (sell[4] - buy[4]) - fees
            writer.writerow([buy[1], utc(buy[0]), utc(sell[0]), buy[3], buy[4], sell[4], f"{fees:.8f}", f"{pnl:.8f}"])


def verify_primary(reference):
    # The supplied primary run fits every order inside the participation cap.
    bars = feeds()
    config = json.loads((HERE / "backtest.json").read_text())
    positions = list(schedule(config, bars))
    cash, fills = ledger(positions, bars)
    assert cash == account(reference)["endingBalance"]
    actual = [(r["eventTime"], r["marketKey"].split("/")[-1], r["side"],
               D(r["lastQty"]), D(r["lastPx"]), D(r["commission"].split()[0])) for r in reference["fills"]]
    assert actual == fills and not reference["participation"]["boundedFills"]
    check_equity(reference, bars, fills)
    trade_table(fills)
    if (WORK / "trades.csv").read_text() != (HERE / "trades.csv").read_text():
        raise ValueError("Trade ledger changed")
    # Keep other dates fixed, re-sizing the remaining buys after each omission.
    worst = min(ledger(positions[:i] + positions[i+1:], bars)[0] for i in range(len(positions)))
    print(f"Lowest return removing one trade: {(worst / 100 - 100):+.6f}%")
    print(f"Verified {len(fills)} fills against a separate decimal implementation")


def replay(name, changes):
    config = json.loads((HERE / "backtest.json").read_text())
    if name == "reversed":
        config["data"].reverse()
    if name == "higher-fee":
        for stream in config["data"]:
            stream["catalogPath"] = stream["catalogPath"].replace("cat10", "cat30")
    config["strategies"][0]["payload"].update(changes)
    path = HERE / "backtest.json"
    if name != "base":
        path = WORK / (name + ".json")
        path.write_text(json.dumps(config, indent=2) + "\n")
    folder = WORK / name
    with (WORK / (name + ".log")).open("w") as log:
        subprocess.run([ENGINE / "src/Bytex.Cli" / BIN / "bytex", "--plugins", HERE / BIN,
                        "backtest", "--config", path, "--output", folder],
                       cwd=ENGINE, stdout=log, stderr=subprocess.STDOUT, check=True)
    return report(folder / config["engine"]["runId"] / "result.json")


def main():
    if not __debug__:
        raise RuntimeError("Run with Python assertions enabled")
    reference = report(HERE / "result.json")
    verify_primary(reference)
    cases = {"base": {}, "reversed": {}, "control": {"ranking": "momentum"},
             "first": {"ranking": "first"}, "first-only": {"ranking": "firstOnly"},
             "higher-fee": {}, "delayed": {"lagHours": 6}, "short": {"window": 42}, "long": {"window": 70}}
    with (WORK / "runs.csv").open("w", newline="") as f:
        writer = csv.writer(f, lineterminator="\n")
        writer.writerow(["run", "positions", "fills", "fees_usdt", "ending_usdt", "net_pct", "max_drawdown_pct"])
        for name, changes in cases.items():
            result = replay(name, changes)
            if name in ("base", "reversed"):
                assert result == reference, name
            if name == "first":
                assert result["fills"] == reference["fills"]
            q = account(result)
            row = [name, result["totalPositions"], len(result["fills"]), f'{q["totalCommissions"]:.8f}',
                   f'{q["endingBalance"]:.8f}', f'{q["returnPercent"]:.6f}', f'{q["maxDrawdownPercent"]:.6f}']
            writer.writerow(row)
            print(*row, flush=True)
    if (WORK / "runs.csv").read_text() != (HERE / "runs.csv").read_text():
        raise ValueError("Comparison table changed")


if __name__ == "__main__":
    main()
