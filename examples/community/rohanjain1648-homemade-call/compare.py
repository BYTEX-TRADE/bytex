"""What simpler rules would have made of the same candles while taking the same risk.

    python compare.py <archives> <result.json>

Every rule gives each coin half of a fixed share of the account, puts the holdings right at the first close of every
week and pays the strategy's costs. The share is set so that the rule's daily returns varied as much as the
strategy's, which is what makes the profits comparable. Python 3.9 or later, standard library only.
"""
import json
import statistics
import sys
from pathlib import Path

sys.dont_write_bytecode = True
from verify import CHOSEN_ON, DAYS, FEE, LOTS, MONDAY, START, WEEK, candles  # noqa: E402


def follow(prices, share, look_back):
    """The account at every close. With a look-back in days, a coin is only held while it is above its price back then."""
    times, cost = sorted(prices["BTCUSDT"]), float(FEE)
    cash, coins, account, week = float(START), dict.fromkeys(prices, 0.0), {}, None
    for i, now in enumerate(times):
        account[now] = cash + sum(coins[s] * prices[s][now] for s in prices)
        this_week = (now - MONDAY) // WEEK
        if week is not None and this_week != week and i >= DAYS * 24:
            for s in prices:
                price = prices[s][now]
                held = look_back is None or price > prices[s][times[i - look_back * 24]]
                change = (share * account[now] / 2 / price if held else 0.0) - coins[s]
                coins[s] += change
                cash -= change * price + abs(change) * price * cost
            account[now] = cash + sum(coins[s] * prices[s][now] for s in prices)
        week = this_week
    return account


def measure(account, start, end):
    """Profit, Sharpe ratio, deepest fall and yearly volatility, from the last value of every UTC day."""
    days = {(now - 1) // 86400: worth for now, worth in account.items() if start <= now <= end}
    worth = list(days.values())
    returns = [b / a - 1 for a, b in zip(worth, worth[1:])]
    peak = fall = 0.0
    for w in worth:
        peak = max(peak, w)
        fall = min(fall, w / peak - 1)
    swing = statistics.stdev(returns)
    return worth[-1] - worth[0], statistics.fmean(returns) / swing * 365**0.5, fall, swing * 365**0.5


def match(prices, look_back, volatility):
    """The share of the account that gives a rule this volatility, found by halving."""
    low, high = 0.0, 1.0
    for _ in range(12):
        share = (low + high) / 2
        account = follow(prices, share, look_back)
        low, high = (share, high) if measure(account, 0, max(account))[3] < volatility else (low, share)
    return share, account


def main(archives, result_path):
    result = json.loads(Path(result_path).read_text(encoding="utf-8"))
    prices = {s: {now: float(close) for now, _, close in candles(archives, s, result["backtestEnd"] // 10**9)} for s in LOTS}
    strategy = {p["timestamp"] // 10**9: float(p["equity"]) for p in result["equityCurves"]["USDT"]}
    volatility = measure(strategy, 0, max(strategy))[3]
    print(f"the strategy's daily returns had a volatility of {volatility:.1%} a year\n")
    print("                                       share   2020-2023: profit  Sharpe    fall   2024-2026: profit  Sharpe    fall")
    rows = [("the strategy", None, strategy)]
    for name, look_back in (("hold", None), ("hold what rose in 56 days", 56), ("hold what rose in 28 days", 28)):
        rows.append((name, *match(prices, look_back, volatility)))
    rows.append(("hold, whatever the risk", 1.0, follow(prices, 1.0, None)))
    for name, share, account in rows:
        before, after = measure(account, 0, CHOSEN_ON), measure(account, CHOSEN_ON, max(account))
        print(f"{name:36}{'' if share is None else f'{share:.1%}':>8}" + "".join(f"{m[0]:20,.0f}{m[1]:8.2f}{m[2]:8.1%}" for m in (before, after)))


if __name__ == "__main__":
    main(*sys.argv[1:])
