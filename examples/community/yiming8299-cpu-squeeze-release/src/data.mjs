// Deterministic synthetic market data: a seeded regime-switching random walk.
// Regimes alternate between quiet contraction (low volatility, sideways —
// where Bollinger Bands squeeze inside the Keltner Channel), trending
// expansion (drift + higher volatility), and sell-offs. The point is a
// reproducible series that exercises the strategy's squeeze, release, trend
// gate and risk exits — it is not a claim about any real market.

export function mulberry32(seed) {
  let a = seed >>> 0;
  return function next() {
    a |= 0; a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function gaussian(rand) {
  // Box–Muller
  const u = Math.max(rand(), 1e-12);
  const v = rand();
  return Math.sqrt(-2 * Math.log(u)) * Math.cos(2 * Math.PI * v);
}

const REGIMES = [
  { name: 'contraction', bars: [180, 420], drift: 0.00000, vol: 0.00045 },
  { name: 'expansion-up', bars: [140, 340], drift: 0.00055, vol: 0.00160 },
  { name: 'contraction', bars: [180, 420], drift: 0.00000, vol: 0.00045 },
  { name: 'sell-off', bars: [100, 260], drift: -0.00070, vol: 0.00190 },
  { name: 'recovery', bars: [140, 320], drift: 0.00040, vol: 0.00130 },
  { name: 'chop', bars: [160, 380], drift: 0.00000, vol: 0.00110 },
];

export function generateBars({ count = 20000, seed = 20261226, startPrice = 100 } = {}) {
  const rand = mulberry32(seed);
  const bars = [];
  let price = startPrice;
  let regimeIndex = 0;
  let regimeLeft = 0;
  let regime = REGIMES[0];
  const startTs = Date.UTC(2026, 0, 1, 0, 0, 0);
  for (let i = 0; i < count; i++) {
    if (regimeLeft === 0) {
      regime = REGIMES[regimeIndex % REGIMES.length];
      regimeIndex++;
      regimeLeft = Math.round(regime.bars[0] + rand() * (regime.bars[1] - regime.bars[0]));
    }
    regimeLeft--;
    const open = price;
    const shock = gaussian(rand) * regime.vol + regime.drift;
    const close = open * Math.exp(shock);
    const wickUp = Math.abs(gaussian(rand)) * regime.vol * 0.6;
    const wickDown = Math.abs(gaussian(rand)) * regime.vol * 0.6;
    const high = Math.max(open, close) * Math.exp(wickUp);
    const low = Math.min(open, close) * Math.exp(-wickDown);
    const volume = Math.round((0.6 + rand()) * (regime.name === 'contraction' ? 60 : 140) * 1000) / 1000;
    bars.push({
      ts: startTs + i * 60_000,
      open: round6(open), high: round6(high), low: round6(low), close: round6(close),
      volume, regime: regime.name,
    });
    price = close;
  }
  return bars;
}

function round6(x) { return Math.round(x * 1e6) / 1e6; }

export function barsToCsv(bars) {
  const lines = ['timestamp,open,high,low,close,volume'];
  for (const b of bars) {
    lines.push(`${b.ts},${b.open},${b.high},${b.low},${b.close},${b.volume}`);
  }
  return lines.join('\n') + '\n';
}
