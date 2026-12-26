// Squeeze-release strategy: the exact logic wired in strategy.json.
//
//   squeeze      Bollinger(20, 2) fully inside Keltner(20, 1.5, ATR10)
//   squeezeHeld  squeeze true for `squeezeBars` consecutive bars (cond.holdFor)
//   armed        flow.latch set by squeezeHeld; in the document it resets
//                on re-entering the entry phase after a close
//                (resetOnPhaseEntry; a buy:filled feedback edge would be a
//                graph cycle). This reference disarms on fill instead.
//   release      close crosses above the Bollinger upper band (cond.cross)
//   trend gate   ADX(14) +DI > -DI and close above EMA(50)
//   entry        armed AND release AND trend gate, only when flat,
//                and not inside the post-loss cooldown (risk.cooldown)
//   stop         Bollinger lower band minus 0.5 x ATR(14) (risk.exit, level anchor)
//   target       2R; stop trails to breakeven after +1R; 240-bar time stop
//   sizing       risk 1% of equity to the stop, notional capped at 25% of equity
import { Adx, Atr, BollingerBands, Ema, KeltnerChannel } from './indicators.mjs';

export const DEFAULT_PARAMS = Object.freeze({
  bbPeriod: 20, bbK: 2,
  kcPeriod: 20, kcK: 1.5, kcAtrPeriod: 10,
  atrPeriod: 14, adxPeriod: 14, trendPeriod: 50,
  squeezeBars: 3,
  stopAtrOffset: 0.5,
  targetR: 2,
  trailAfterR: 1,
  timeStopBars: 240,
  cooldownBars: 30,
  riskPct: 1,
  maxPercentOfBalance: 25,
});

export class SqueezeRelease {
  constructor(params = {}) {
    this.p = { ...DEFAULT_PARAMS, ...params };
    this.bb = new BollingerBands(this.p.bbPeriod, this.p.bbK);
    this.kc = new KeltnerChannel(this.p.kcPeriod, this.p.kcK, this.p.kcAtrPeriod);
    this.atr = new Atr(this.p.atrPeriod);
    this.adx = new Adx(this.p.adxPeriod);
    this.trend = new Ema(this.p.trendPeriod);
    this.squeezeStreak = 0;
    this.armed = false;
    this.prevClose = null;
    this.prevBbUpper = null;
    this.barIndex = -1;
    this.state = null;
  }

  get initialized() {
    return this.bb.initialized && this.kc.initialized && this.atr.initialized
      && this.adx.initialized && this.trend.initialized;
  }

  // Feed one closed bar. Returns a snapshot; `signal` is true on the bar the
  // entry condition fires (the backtester fills at the next bar's open).
  update(bar) {
    this.barIndex++;
    const bb = this.bb.update(bar);
    const kc = this.kc.update(bar);
    const atr = this.atr.update(bar);
    const adx = this.adx.update(bar);
    const trend = this.trend.update(bar.close);

    const squeeze = this.bb.initialized && this.kc.initialized
      && bb.upper < kc.upper && bb.lower > kc.lower;
    this.squeezeStreak = squeeze ? this.squeezeStreak + 1 : 0;
    if (this.squeezeStreak >= this.p.squeezeBars) this.armed = true;

    const release = this.prevClose !== null && this.prevBbUpper !== null
      && this.prevClose <= this.prevBbUpper && bar.close > bb.upper;
    const trendOk = adx.plusDi > adx.minusDi && bar.close > trend;
    const signal = this.initialized && this.armed && release && trendOk;

    const snapshot = {
      index: this.barIndex, ts: bar.ts, close: bar.close,
      bb, kc, atr, adx, trend,
      squeeze, squeezeStreak: this.squeezeStreak, armed: this.armed,
      release, trendOk, signal,
      stopLevel: bb.lower - this.p.stopAtrOffset * atr,
      initialized: this.initialized,
    };
    this.prevClose = bar.close;
    this.prevBbUpper = bb.upper;
    this.state = snapshot;
    return snapshot;
  }

  // Reference model: disarm on fill (document: latch resets on phase re-entry).
  onEntryFilled() { this.armed = false; this.squeezeStreak = 0; }

  reset() {
    this.bb.reset(); this.kc.reset(); this.atr.reset(); this.adx.reset(); this.trend.reset();
    this.squeezeStreak = 0; this.armed = false;
    this.prevClose = null; this.prevBbUpper = null; this.barIndex = -1; this.state = null;
  }
}
