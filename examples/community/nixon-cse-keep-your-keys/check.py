#!/usr/bin/env python3
"""Recalculate the README's figures from Bytex's own reports.

  python3 check.py ./reports           compare the README with the reports; exit 1 if anything differs
  python3 check.py ./reports --write   fill the README in from README.template.md
"""
import json, pathlib, re, sys

HERE = pathlib.Path(__file__).parent
START = 100_000.0


def load(folder, run):
    path = folder / run / "result.json"
    return json.loads(path.read_text()) if path.exists() else None


def figures(result, prices):
    """Work from balances, fills and transfers. All accounts together must match Bytex's own total to the cent."""
    if result["faultedStrategies"]:
        raise SystemExit(f"{result['runId']}: the strategy stopped with an error.")
    held = worth(result, prices)
    fills = result["fills"]
    home = "EXCHANGE1" if "one-exchange" in result["runId"] else "WALLET"
    end = held[home]
    charges = result["moduleCharges"]
    late = sum(written_off(c, prices) for c in charges if c["reason"].endswith("written off")) or 0.0
    curve = equity(result, prices)
    if abs(sum(held.values()) - curve[result["backtestEnd"]]) > 0.01:
        raise SystemExit(f"{result['runId']}: the accounts add up to {sum(held.values()):,.2f}, not Bytex's total.")
    print(f"{result['runId']}: {end:,.2f} at home, {sum(held.values()) - end:,.2f} left on other accounts, {late:,.2f} written off")
    dollars = next(c for c in result["currencies"] if c["currency"] == "USDT")
    return {
        "end": f"${end:,.0f}",
        "late": f"${late:,.2f}",
        "latePercent": f"{100 * late / START:.1f}%",
        "fall": f"{100 * deepest_fall(curve.values()):.1f}%",
        "held": "100%" if home == "EXCHANGE1" else f"{100 * most_held(charges, curve, prices):.1f}%",
        "endingBalance": f"{dollars['endingBalance']:,.2f}",
        "maxDrawdown": f"{dollars['maxDrawdown']:,.2f}",
        "maxDrawdownPercent": f"{dollars['maxDrawdownPercent']:.2f}%",
        "totalCommissions": f"{dollars['totalCommissions']:,.2f}",
        "orders": f"{result['totalOrders']:,}",
        "fills": f"{len(fills):,}",
        "transfers": f"{sum(c['reason'].endswith(': fee') for c in charges):,}",
    }, end


def worth(result, prices):
    """What each account holds at the end, in dollars. Bytex lists every balance change, so the last one counts."""
    last = {(row["accountId"].split("-")[0], row["currency"]): row["total"] for row in result["accounts"]}
    values = dict.fromkeys((account for account, _ in last), 0.0)
    for (account, currency), total in last.items():
        values[account] += total if currency == "USDT" else total * prices[result["backtestEnd"]]
    return values


def coin(result):
    return next(currency for currency in result["equityCurves"] if currency != "USDT")


def written_off(charge, prices):
    """The strategy gives up on one candle and Bytex books it with the next, so a coin is priced at the candle before."""
    if charge["currency"] == "USDT":
        return -charge["amount"]
    price = prices[max(t for t in prices if t < charge["timestamp"])]
    return int(-charge["amount"] * price * 100) / 100


def equity(result, prices):
    """Bytex keeps one curve per currency. A lost coin shows on its own one, so the two are added at each hour's price."""
    dollars, coins = result["equityCurves"]["USDT"], result["equityCurves"][coin(result)]
    return {
        d["timestamp"]: d["equity"] + c["equity"] * prices[d["timestamp"]] for d, c in zip(dollars, coins)
    }


def most_held(charges, curve, prices):
    """The largest slice ever on an exchange, as it arrived or left, as a share of all the money at that moment."""
    return max(
        abs(c["amount"]) * (1 if c["currency"] == "USDT" else prices[c["timestamp"]]) / curve[c["timestamp"]]
        for c in charges if c["module"] == "keepYourKeys.exchange"
    )


def closes(folder):
    path = pathlib.Path(folder) / "candles.csv"
    if not path.exists():
        raise SystemExit("Prepare the prices with get_data.py first.")
    rows = (line.split(",") for line in path.read_text().splitlines()[1:])
    return {int(row[0]) * 1_000_000: float(row[4]) for row in rows}


def holding(prices):
    """Buy the coin with everything at the first price, pay the 0.1% fee, and wait."""
    values = [START * 0.999 * price / next(iter(prices.values())) for price in prices.values()]
    return {"end": f"${values[-1]:,.0f}", "fall": f"{100 * deepest_fall(values):.1f}%"}


def deepest_fall(values):
    peak, fall = 0.0, 0.0
    for value in values:
        peak = max(peak, value)
        fall = max(fall, 1 - value / peak)
    return fall


def main():
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    folder, write = pathlib.Path(sys.argv[1]), "--write" in sys.argv
    template = (HERE / "README.template.md").read_text()
    prices, missing = closes("data"), []
    values = {f"hold.{key}": value for key, value in holding(prices).items()}
    for run in sorted({m.split(".")[0] for m in re.findall(r"{{([\w-]+\.\w+)}}", template)} - {"hold"}):
        result = load(folder, run)
        if result is None:
            missing.append(run)
            continue
        found, _ = figures(result, prices)
        values.update({f"{run}.{key}": value for key, value in found.items()})
    if missing:
        raise SystemExit("No report for: " + ", ".join(missing))
    text = re.sub(r"{{([\w-]+\.\w+)}}", lambda m: values[m.group(1)], template)
    readme = HERE / "README.md"
    if write:
        readme.write_text(text)
        print("README.md written.")
    elif not readme.exists() or readme.read_text() != text:
        raise SystemExit("README.md does not match the reports. Run again with --write.")
    else:
        print("All", template.count("{{"), "figures in the README match.")


if __name__ == "__main__":
    main()
