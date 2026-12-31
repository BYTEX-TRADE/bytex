"""Offline regression checks using a built BYTEX CLI and synthetic bars."""
import json
import shutil
import subprocess
import sys
from decimal import Decimal
from pathlib import Path
from tempfile import TemporaryDirectory

ENTRY = Path(__file__).resolve().parent
RELATIVE = Path("examples/community") / ENTRY.name
CLI = Path(sys.argv[1]).resolve() if __name__ == "__main__" else None
MINUTE = 60_000_000
START = 1793491200000000
NORMAL = ["1"] * 10
RECOVERY = ["1"] * 1600
DROP = ["0.994"] * 5 + ["0.989"] * 5 + ["0.970"] * 100


def run_case(prices, sides):
    with TemporaryDirectory() as temp:
        root = Path(temp)
        entry = root / RELATIVE
        entry.mkdir(parents=True)
        for file in ("strategy.json", "backtest.json", "usd1usdt-instrument.json"):
            shutil.copy(ENTRY / file, entry)

        def cli(*args):
            subprocess.run(["dotnet", CLI, *args], cwd=root, check=True,
                           stdout=subprocess.DEVNULL)

        cli("catalog", "add-instrument", "--path", "./catalog",
            "--file", entry / "usd1usdt-instrument.json")
        # Seed each slower series with one healthy close, then drive the minute feed.
        for tf in ("minute/15", "hour/1", "day/1", "week/1", "month/1", "minute/1"):
            primary = tf == "minute/1"
            with (root / "bars.csv").open("w") as out:
                for i, px in enumerate(prices if primary else ["1"]):
                    t = START + MINUTE * (i + int(primary))
                    print(t, px, px, px, px, 1000000, t, sep=",", file=out)
            cli("catalog", "import-csv", "--path", "./catalog", "--file", "bars.csv",
                "--kind", "bars", "--instrument", "bx-market:v2/BINANCE/USD1USDT",
                "--candle-series", f"bx-candle:v2/BINANCE/USD1USDT/{tf}/last/provider",
                "--timestamp-format", "unix_us", "--no-header",
                "--columns", "timestamp=6,open=1,high=2,low=3,close=4,volume=5")
        cli("backtest", "--config", RELATIVE / "backtest.json", "--output", "./reports")
        result = json.loads((root / "reports/depeg-strategy/result.json").read_text(),
                            parse_float=Decimal)
        assert not result["faultedStrategies"]
        assert all(o["status"] == "filled" for o in result["orders"])
        balance = Decimal(10000)
        sequence = []
        last_sale = None
        for fill in result["fills"]:
            side = fill["side"]
            if not sequence or sequence[-1] != side:
                sequence.append(side)
            qty = Decimal(fill["lastQty"])
            if side == "sell":
                balance -= qty
                last_sale = fill["eventTime"]
            else:
                assert fill["eventTime"] - last_sale >= 1440 * MINUTE * 1000
                balance += qty
            assert balance >= 0
        assert sequence == sides, sequence
        actual = next(c["endingBalance"] for c in result["currencies"] if c["currency"] == "USD1")
        assert balance == actual
        return balance, result["fills"]


if __name__ == "__main__":
    balance, fills = run_case(NORMAL + ["0.995", "0.990"] + RECOVERY, ["sell", "buy"])
    assert fills[0]["lastPx"] == "0.99000" and Decimal(fills[0]["lastQty"]) == 5000
    assert 9800 < balance < 10000
    print("PASS strict thresholds and partial recovery")
    for first in (DROP, ["0.970"]):
        balance, fills = run_case(NORMAL + first + RECOVERY + DROP, ["sell", "buy", "sell"])
        assert balance == 0
        assert sum(Decimal(f["lastQty"]) for f in fills[:2]) == 10000
        print("PASS repeated exit after", first[0])
