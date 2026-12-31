"""Additional engine comparisons chosen after observing the primary BTC result."""
from scenarios import CASES, configuration


def cases():
    for name in CASES:
        yield name, configuration(name)
    for asset in ("btc", "eth"):
        for pct in (20, 60, 80):
            spec = configuration(asset)
            spec["strategies"][0]["payload"]["fraction"] = pct / 100
            yield asset + str(pct), spec
    # Additional fragility checks on the exploratory 60% comparison.
    for name in ("stress", "lag6"):
        spec = configuration(name)
        spec["strategies"][0]["payload"]["fraction"] = 0.6
        yield name + "-60", spec
