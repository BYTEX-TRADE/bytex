import json, os, sim
HERE = os.path.dirname(os.path.abspath(__file__))

def test_strategy_document_shape():
    d = json.load(open(os.path.join(HERE, "strategy.json")))
    assert d["schemaVersion"] == "2.0"
    ids = {n["id"] for n in d["nodes"]}
    for e in d["edges"]:
        assert e["from"].rsplit(":", 1)[0] in ids
        assert e["to"].rsplit(":", 1)[0] in ids
    params = {p["name"]: p["value"] for p in d["parameters"]}
    assert params == {"fast": "24", "slow": "96", "sizePercent": "20"}

def test_backtest_config_points_at_strategy():
    c = json.load(open(os.path.join(HERE, "backtest.json")))
    payload = c["strategies"][0]["payload"]
    assert payload["documentPath"].endswith("strategy.json")
    assert payload["parameterOverrides"] == {"fast": 24, "slow": 96}

def test_sim_deterministic_and_no_lookahead_shape():
    bars = sim.gen_bars(seed=42, n=3000)
    assert bars == sim.gen_bars(seed=42, n=3000)
    r1, r2 = sim.run(bars), sim.run(bars)
    assert r1 == r2
    assert r1["closed_trades"] > 0
    assert 0 <= r1["max_drawdown_pct"] < 100

def test_ema_warmup():
    e = sim.ema_series([1.0] * 50, 24)
    assert e[22] is None and e[23] == 1.0
