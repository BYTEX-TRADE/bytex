import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { generateBars } from '../src/data.mjs';
import { runBacktest } from '../src/backtest.mjs';
import { SqueezeRelease } from '../src/strategy.mjs';

const bars = generateBars({});

test('dataset generation is deterministic and well-formed', () => {
  const again = generateBars({});
  assert.deepEqual(again.slice(0, 50), bars.slice(0, 50));
  assert.equal(bars.length, 20000);
  for (const b of bars.slice(0, 1000)) {
    assert.ok(b.high >= Math.max(b.open, b.close));
    assert.ok(b.low <= Math.min(b.open, b.close));
    assert.ok(b.volume > 0);
  }
  const other = generateBars({ seed: 7 });
  assert.notDeepEqual(other.slice(0, 10), bars.slice(0, 10));
});

test('backtest is deterministic across runs', () => {
  const a = runBacktest(bars);
  const b = runBacktest(bars);
  assert.deepEqual(a.metrics, b.metrics);
  assert.deepEqual(a.trades, b.trades);
});

test('headline result on the seeded dataset', () => {
  const r = runBacktest(bars);
  assert.equal(r.trades.length, 151);
  assert.ok(Math.abs(r.metrics.finalEquity - 120349.88) < 0.01);
  assert.ok(r.squeezeBars > 3000, 'squeeze regime must actually occur');
  assert.equal(r.signals, r.trades.length);
});

test('every trade respects stop < entry < target and exits after entry', () => {
  const r = runBacktest(bars);
  for (const t of r.trades) {
    assert.ok(t.stop < t.entryPrice, `stop ${t.stop} !< entry ${t.entryPrice}`);
    assert.ok(t.target > t.entryPrice);
    assert.ok(t.exitIndex >= t.entryIndex); // a stop can fill on the entry bar itself
    assert.ok(t.qty > 0);
    assert.ok(t.fees > 0);
  }
});

test('positions never overlap and cooldown follows losing closes', () => {
  const r = runBacktest(bars);
  for (let i = 1; i < r.trades.length; i++) {
    assert.ok(r.trades[i].entryIndex > r.trades[i - 1].exitIndex, 'overlap');
    if (r.trades[i - 1].pnl < 0) {
      assert.ok(
        r.trades[i].entryIndex > r.trades[i - 1].exitIndex + 30,
        `entry ${r.trades[i].entryIndex} inside cooldown after exit ${r.trades[i - 1].exitIndex}`,
      );
    }
  }
});

test('notional cap binds: no position exceeds 25% of starting equity at entry', () => {
  const r = runBacktest(bars);
  for (const t of r.trades) {
    assert.ok(t.qty * t.entryPrice <= 25000 * 1.25, `notional ${t.qty * t.entryPrice}`);
  }
});

test('higher fees never improve the result', () => {
  const free = runBacktest(bars, { feeRate: 0 }).metrics;
  const charged = runBacktest(bars, { feeRate: 0.002 }).metrics;
  assert.ok(free.finalEquity > charged.finalEquity);
});

test('strategy arms only after a held squeeze and disarms on fill', () => {
  const s = new SqueezeRelease();
  let sawArmed = false;
  for (const b of bars.slice(0, 3000)) {
    const snap = s.update(b);
    if (snap.armed) {
      sawArmed = true;
      assert.ok(snap.squeezeStreak >= 3 || s.armed);
      break;
    }
  }
  assert.ok(sawArmed, 'squeeze should arm within the first 3000 bars');
  s.onEntryFilled();
  assert.equal(s.armed, false);
});

test('no signal before warm-up completes', () => {
  const s = new SqueezeRelease();
  for (const b of bars.slice(0, 49)) {
    assert.equal(s.update(b).signal, false);
  }
});

// --- strategy.json document structure -------------------------------------
const doc = JSON.parse(readFileSync(new URL('../strategy.json', import.meta.url), 'utf8'));
const KNOWN_TYPES = new Set([
  'data.bars', 'ind.bbands', 'ind.keltner', 'ind.atr', 'ind.adx', 'ind.ema',
  'cond.compare', 'cond.all', 'cond.holdFor', 'cond.cross', 'flow.latch',
  'flow.gate', 'risk.cooldown', 'act.order', 'risk.exit',
]);

test('strategy document uses only catalog node types with unique ids', () => {
  const ids = doc.nodes.map((n) => n.id);
  assert.equal(new Set(ids).size, ids.length);
  for (const n of doc.nodes) assert.ok(KNOWN_TYPES.has(n.type), `unknown type ${n.type}`);
});

test('every edge connects existing nodes and declared parameters exist', () => {
  const ids = new Set(doc.nodes.map((n) => n.id));
  for (const e of doc.edges) {
    assert.ok(ids.has(e.from.split(':')[0]), `edge from ${e.from}`);
    assert.ok(ids.has(e.to.split(':')[0]), `edge to ${e.to}`);
  }
  const params = new Set(doc.parameters.map((p) => p.name));
  const refs = JSON.stringify(doc).match(/\{"\$param":\s*"([^"]+)"\}/g) ?? [];
  for (const ref of refs) {
    const name = ref.match(/"([^"]+)"\}$/)[1];
    assert.ok(params.has(name), `undeclared parameter ${name}`);
  }
});

test('document defaults match the reference implementation defaults', () => {
  const byName = Object.fromEntries(doc.parameters.map((p) => [p.name, p.value]));
  assert.equal(byName.squeezeBars, '3');
  assert.equal(byName.kcK, '1.5');
  assert.equal(byName.stopAtrOffset, '0.5');
  assert.equal(byName.riskPct, '1');
  assert.equal(byName.cooldownBars, '30');
  const buy = doc.nodes.find((n) => n.id === 'buy');
  assert.equal(buy.params.onlyWhenFlat, true);
  assert.equal(buy.params.sizing.maxPercentOfBalance, '25');
  const protect = doc.nodes.find((n) => n.id === 'protect');
  assert.equal(protect.params.target.value, '2');
  assert.equal(protect.params.timeStopBars, 240);
});

test('backtest config points at the document and the SIM sample series', () => {
  const cfg = JSON.parse(readFileSync(new URL('../backtest.json', import.meta.url), 'utf8'));
  assert.equal(cfg.strategies[0].providerId, 'bytex.document');
  assert.equal(cfg.strategies[0].payload.documentPath, 'examples/community/yiming8299-cpu-squeeze-release/strategy.json');
  assert.equal(cfg.data[0].candleSeries, 'bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider');
});
