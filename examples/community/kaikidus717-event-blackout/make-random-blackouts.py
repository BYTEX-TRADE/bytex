#!/usr/bin/env python3
"""Builds the control calendars of arm C and the runnable config for each one.

Two modes, both keeping the real calendar's event count and window length:

  uniform  random times anywhere in the window
  clock    keeps each real event's time of day and randomises only the date, which
           separates "the release mattered" from "that hour mattered"

    python make-random-blackouts.py calendar.json \
        --start 2023-01-01T00:00:00Z --end 2026-11-30T23:00:00Z \
        --seeds 1,2,3,4,5 --mode uniform

For each seed it writes, under --outdir, calendar-<mode>-<seed>.json in the same shape as
calendar.json, and next to this script backtest-c-<mode>-seed<seed>.json: a copy of
backtest-on.json with calendarPath pointed at the generated calendar, ready to run.
Neither file is committed: both are rebuilt deterministically from the seed.
"""
import argparse
import datetime as dt
import json
import os
import pathlib
import random


def epoch(iso: str) -> int:
    return int(dt.datetime.fromisoformat(iso.replace("Z", "+00:00")).timestamp())


def repo_root_of_script() -> pathlib.Path | None:
    """The repository root, found from this file's own location.

    Derived rather than hard-coded, so the strategy folder can be renamed without
    editing anything the script writes.
    """
    here = pathlib.Path(__file__).resolve().parent
    for candidate in [here, *here.parents]:
        if (candidate / "Bytex.slnx").exists() or (candidate / "src").is_dir():
            return candidate
    return None


def repo_relative(path: pathlib.Path, root: pathlib.Path | None, here: pathlib.Path) -> str:
    """The path a backtest config should carry: relative to the repository root."""
    if root is not None:
        try:
            return path.resolve().relative_to(root).as_posix()
        except ValueError:
            pass
    return (here / path.name).as_posix()


def write_config(mode: str, seed: int, calendar_rel: str) -> None:
    """A copy of backtest-on.json that loads the generated calendar instead."""
    here = pathlib.Path(__file__).resolve().parent
    base = here / "backtest-on.json"
    if not base.exists():
        return
    cfg = json.loads(base.read_text(encoding="utf-8"))
    cfg["engine"]["runId"] = f"event-blackout-arm-c-{mode}-seed{seed}"
    payload = cfg["strategies"][0]["payload"]
    payload["strategyId"] = f"EventBlackout-C-{mode}-{seed}"
    payload["calendarPath"] = calendar_rel
    out = here / f"backtest-c-{mode}-seed{seed}.json"
    out.write_text(json.dumps(cfg, indent=2), encoding="utf-8")
    print(f"{out}  (config for seed {seed})")


def main() -> None:
    p = argparse.ArgumentParser()
    p.add_argument("calendar")
    p.add_argument("--start", required=True)
    p.add_argument("--end", required=True)
    p.add_argument("--seeds", default="1,2,3,4,5")
    p.add_argument("--mode", choices=["uniform", "clock"], default="uniform",
                   help="uniform: random times anywhere; clock: keep each real event's time of day, "
                        "randomise only the date")
    p.add_argument("--outdir", default="random")
    p.add_argument("--margin-days", type=int, default=7,
                   help="keep draws this many days away from either end")
    args = p.parse_args()

    with open(args.calendar, encoding="utf-8") as f:
        real = json.load(f)

    lo = epoch(args.start) + args.margin_days * 86400
    hi = epoch(args.end) - args.margin_days * 86400

    # Count only the real events that fall inside the backtest window: those are the
    # ones the blackout can act on, so the random calendars must match that number.
    count = sum(1 for e in real["events"] if lo <= e["epochSeconds"] <= hi)

    import os
    os.makedirs(args.outdir, exist_ok=True)
    root = repo_root_of_script()
    here = pathlib.Path(__file__).resolve().parent

    for seed in (int(s) for s in args.seeds.split(",")):
        rng = random.Random(seed)
        if args.mode == "uniform":
            # sample distinct hours: a random blackout lands on a bar, like the real events do
            hours = sorted(rng.sample(range(lo // 3600, hi // 3600), count))
            stamps = [h * 3600 for h in hours]
        else:
            # "clock": keep each real event's time of day, randomise only the date. This
            # separates the event from the hour of day: if the clock control behaves like
            # the real calendar, the dates carried no information, only the hours did.
            real_events = [e for e in real["events"] if lo <= e["epochSeconds"] <= hi]
            seconds_of_day = [e["epochSeconds"] % 86400 for e in real_events]
            days = sorted(rng.sample(range(lo // 86400, hi // 86400), len(seconds_of_day)))
            stamps = sorted(d * 86400 + s for d, s in zip(days, seconds_of_day))
        events = [
            {
                "id": f"RAND-{seed}-{i + 1:03d}",
                "kind": f"random-{args.mode}",
                "utc": dt.datetime.fromtimestamp(t, dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
                "epochSeconds": t,
                "source": f"make-random-blackouts.py mode={args.mode} seed={seed}",
            }
            for i, t in enumerate(stamps)
        ]
        path = os.path.join(args.outdir, f"calendar-{args.mode}-{seed}.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump({"description": f"arm C ({args.mode}): {count} random blackouts, seed {seed}",
                       "seed": seed, "mode": args.mode, "events": events}, f, indent=2)
        print(f"{path}  ({len(events)} events)")
        # the config's path is relative to the repository root, the way backtest-on.json's is
        write_config(args.mode, seed, repo_relative(pathlib.Path(path), root, here))


if __name__ == "__main__":
    main()
