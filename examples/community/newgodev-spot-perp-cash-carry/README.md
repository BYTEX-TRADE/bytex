# SpotPerpCashCarry — 4-Major Delta-Neutral Spot + Perpetual Basis & Funding Cash-and-Carry

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Engine baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Plugin ID:** `newgodev.spot-perp-cash-carry` (`SpotPerpCashCarry.dll`)
- **Type:** C# `Strategy<SpotPerpCashCarryConfig>` plugin, pure `decimal` math (no `double`/`float`)
- **Markets:** Binance Spot + USD-M perpetual for `BTC`, `ETH`, `SOL`, `BNB` (8 instruments), 4h bars, real perpetual funding settlements
- **Window:** spot bars `2020-01-01` to `2026-12-24`, perp bars and funding from `2022-01-04`, so trading begins in 2022 (about 5 years of trading), starting balance `100,000 USDT`, one `BINANCE` margin account at `2.0x`

## 1. Idea

When leveraged longs outnumber shorts, a perpetual trades with positive funding and longs pay shorts. Buy `+Q` of the spot coin and short exactly `-Q` of its perpetual: price moves cancel and the funding is what is left. The strategy does this on four coins and only while the carry covers the cost of getting in and out.

1. **Two funding averages** from `SubscribeFundingRates`: fast (`9` settlements, about 3 days) and slow (`42`, about 14 days). Entry needs both above `entryMinFundingRate = 0.00007`.
2. **Basis and fee gate:** basis is `(perp - spot) / spot`. Entry is refused in backwardation worse than `-20 bps`, and the expected 21-day funding plus a conservative basis credit, less the `30 bps` round-trip taker fees (Spot `0.10%` x2, Perp `0.05%` x2), must clear `minNetEdgeOverFees = 0.0015`.
3. **Exits:** `18`-bar (3 day) minimum hold; exit after `6` consecutive bars of fast funding `<= 0`; immediate exit if fast funding `<= -0.0001` or the perp premium widens `>= +250 bps` against the short leg.
4. **Sizing and execution:** capital is split across active coins by expected net yield (single coin `<= 0.40` of equity per leg, portfolio `<= 0.85` per leg). Quantities are rounded to the coarser lot step so spot and perp quantities are identical. Both legs are checked before either is sent. Orders are `LimitOrder`s at `bar.Close` in two passes (reduce first, then add), a drawdown brake scales exposure, and `OnSave`/`OnLoad` persist all state.

## 2. Results (`result.json`, from the run of `backtest.json`)

Dual catalog: Spot bars from `catalog_4majors_4h_2020_2026` and perp bars plus funding from `catalog_perp_4majors_2022_2026`. Spot-only bars before the perp stream starts are ignored by the strategy.

| Metric | Value |
| --- | ---: |
| Starting balance | `100,000.00 USDT` |
| Ending balance (realized) | `117,687.46 USDT` |
| Unrealized P&L at end | `+363.82 USDT` |
| Total net P&L | **`+18,051.28 USDT` (`+18.05%`)** |
| Sharpe / Sortino | `2.78` / `4.10` |
| Profit factor / expectancy per position | `0.98` / `-79.47 USDT` (see note below) |
| Max drawdown | `1.80%` (`1,856.15 USDT`) |
| Orders | `364` |
| Positions | `64` (`62` closed, `2` open), `50.0%` win rate (`31` W / `31` L), average duration `73d 10h 43m` |
| Commissions | `5,535.38 USDT` |
| Funding settlements | `6,748`, net **`+22,700.63 USDT`** |
| Liquidations / faulted strategies | `0` / `0` |
| Engine iterations | `125,225` |

Funding by instrument: `BTCUSDT-PERP +7,925.37`, `ETHUSDT-PERP +6,962.76`, `SOLUSDT-PERP +6,003.67`, `BNBUSDT-PERP +1,808.84` USDT (per-instrument figures are rounded and sum to `22,700.64`).

Reconciliation: `117,687.46 + 363.82 - 100,000.00 = 18,051.28`. Funding less commissions is `22,700.63 - 5,535.38 = 17,165.25`; the remaining `+886.03 USDT` is net spot/perp trading P&L (basis convergence).

**Ablation:** with the funding streams removed the strategy places `0` orders and ends flat at `0.00%`, so it takes no directional exposure without funding.

**Note on profit factor:** the position-level `profitFactor` in `result.json` is `0.98` and the per-position expectancy is negative, because the spot and perp legs are separate positions and together realise `-5,013.17 USDT`. The strategy is profitable only because of the `+22,700.63 USDT` of funding received (funding is not part of position PnL). Read the position table together with the funding table, not on its own.

**Determinism:** two consecutive `--plugins` Release runs produced identical CSVs and identical normalized `result.json` (SHA-256 prefix `43c0f5d453cb0ae2`; LF-normalized, as committed, full `result.json` SHA-256 `540cf08a063436dfee0f20fdca759ca7e25f782318eca94c3caa8e193e56f225`).

## 3. Reproduce

From the repository root (`.NET 10 SDK`).

```bash
# 1. Fetch Spot + USD-M perpetual bars and funding (about 5 years)
dotnet run --project examples/community/newgodev-spot-perp-cash-carry/tools/FetchCatalog.csproj -- \
  --output ./catalog --start 2022-01-01T00:00:00Z --end 2026-12-20T04:00:00Z

# 2. Unit and integration tests (20 tests)
dotnet test examples/community/newgodev-spot-perp-cash-carry/tests/SpotPerpCashCarry.Tests.csproj

# 3. Build the plugin and run the backtest
dotnet build examples/community/newgodev-spot-perp-cash-carry/SpotPerpCashCarry.csproj -c Release -o ./plugins/spot-perp-cash-carry
dotnet run -c Release --project src/Bytex.Cli -- --plugins ./plugins/spot-perp-cash-carry \
  backtest --config examples/community/newgodev-spot-perp-cash-carry/backtest.json --output ./reports
```

Run step 3 twice to confirm identical results (ignoring `runStarted`, `runFinished`, `elapsedSeconds`).

## 4. Risks and limits

- **One margin account:** spot and perp share one `BINANCE` margin account (`2.0x`), as under portfolio margin. With separate spot and futures wallets, a sharp rally would require moving collateral to the futures side to keep the short perp from liquidating.
- **Low-funding regimes:** when funding is near zero or negative the strategy stays in cash and earns nothing.
- **Execution model:** every fill pays full taker fees at the bar close under `BarExecutionMode.OhlcPath`. Bar-level tests do not model order-book depth, delistings, or exchange auto-deleveraging. A live version would need a monitor for leg imbalance.

---

### Provenance & Verification Notes

- **AI disclosure:** Strategy design, verification scripts, and documentation were assisted by an AI coding assistant under human direction; all builds, tests, validations, and backtests were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`).
