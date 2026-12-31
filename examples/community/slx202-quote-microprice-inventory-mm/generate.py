"""Deterministic L1 simulation. Integer ticks and milli-ETH throughout, no strategy inputs."""
import argparse
import csv
import hashlib
import io
from pathlib import Path
from random import Random


def fixed(number, places):
    whole, part = divmod(number, 10 ** places)
    return f"{whole}.{part:0{places}d}"


def generate(seed, count):
    rng = Random(seed)
    center, pressure, fast = 300_000, 0, False
    for second in range(count):
        # Two-state Markov volatility, mean durations of 200 and 40 observations.
        if rng.randrange(40 if fast else 200) == 0:
            fast = not fast
        # The previous queue imbalance can influence the next price, never vice versa.
        noise = sum(rng.randint(-500, 500) for _ in range(12))
        move = (noise * (42 if fast else 10) + 500) // 1000 + (pressure + 65) // 130
        if not fast and rng.randrange(4) == 0:
            move = 0
        if rng.randrange(250) == 0:
            move += rng.choice((-1, 1)) * rng.randint(90, 210)
        center += move
        shock = rng.randint(-370, 370)
        pressure = min(880, max(-880, (3 * pressure) // 4 + shock))
        spread = (rng.randint(7, 22) if fast else rng.randint(2, 7)) + min(25, abs(move) // 6)
        bid = center - spread // 2
        depth = rng.randint(3000, 10000) if fast else rng.randint(8000, 24000)
        buy = max(750, depth * (1000 + pressure) // 2000)
        sell = max(750, depth * (1000 - pressure) // 2000)
        yield (1735689600000 + 1000 * second, fixed(bid, 2), fixed(bid + spread, 2),
               fixed(buy, 3), fixed(sell, 3))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("directory", type=Path)
    parser.add_argument("--seed", type=int, required=True)
    parser.add_argument("--count", type=int, required=True)
    args = parser.parse_args()
    if args.count < 1:
        parser.error("count must be positive")
    out = io.StringIO(newline="")
    writer = csv.writer(out, lineterminator="\n")
    writer.writerow(("timestamp", "bid", "ask", "bid_size", "ask_size"))
    writer.writerows(generate(args.seed, args.count))
    data = out.getvalue().encode("ascii")
    args.directory.mkdir(parents=True, exist_ok=True)
    file = args.directory / "quotes.csv"
    file.write_bytes(data)
    print(file, args.count, hashlib.sha256(data).hexdigest())
