using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Xh1994.FundingRegimeCarry;

internal static class Program
{
    private const int DefaultBars = 1_440; // 60 UTC days of 1-hour bars
    private const ulong DefaultSeed = 20_261_224UL;

    private static int Main(string[] args)
    {
        string command = args.Length > 0 ? args[0] : "write-catalog";
        if (!string.Equals(command, "write-catalog", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Usage: dotnet run --project examples/community/xh1994-funding-regime-carry -- write-catalog [path] [bars] [seed]");
            return 1;
        }

        string path = args.Length > 1 ? args[1] : "./catalog-funding-carry";
        int barCount = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : DefaultBars;
        ulong seed = args.Length > 3 ? ulong.Parse(args[3], CultureInfo.InvariantCulture) : DefaultSeed;

        Venue venue = new("SIM");
        CryptoPerpetual perp = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSDT-PERP"), venue),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC,
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 1,
            SizePrecision = 3,
            PriceIncrement = new Price(0.1m, 1),
            SizeIncrement = new Quantity(0.001m, 3),
            MinQuantity = new Quantity(0.005m, 3),
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
            MakerFee = 0.0002m,
            TakerFee = 0.0005m,
        });

        CandleSeries series = new(perp.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        (List<Bar> bars, List<FundingRateUpdate> funding) = GeneratePerpetualDataset(perp, series, barCount, seed);

        MarketArchive catalog = new(path);
        catalog.WriteInstrumentsAsync([perp]).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
        catalog.WriteFundingRatesAsync(funding).GetAwaiter().GetResult();

        IReadOnlyList<CatalogProblem> problems = catalog.Check();
        if (problems.Count > 0)
        {
            Console.Error.WriteLine($"Catalog check reported {problems.Count} problem(s): {problems[0]}");
            return 2;
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Wrote {perp.Id}, {bars.Count} 1h bars of {series}, and {funding.Count} 8h funding settlements (seed={seed}) to {catalog.RootPath}"));
        return 0;
    }

    /// <summary>
    /// Platform-independent integer SplitMix64 Markov regime generator producing 1-hour perpetual OHLCV bars
    /// and 8-hourly funding settlements across neutral consolidation, crowded build-ups, deleveraging unwinds,
    /// and adverse blow-off / cascade continuations (where crowded trends keep extending and stop out early faders).
    /// </summary>
    private static (List<Bar> Bars, List<FundingRateUpdate> Funding) GeneratePerpetualDataset(
        CryptoPerpetual perp,
        CandleSeries series,
        int barCount,
        ulong seed)
    {
        ulong state = seed;
        List<Bar> bars = new(barCount);
        List<FundingRateUpdate> funding = new((barCount / 8) + 2);

        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        const long hourNanos = 3_600_000_000_000L;
        const long eightHourNanos = 8L * hourNanos;

        decimal closeTenths = 94_000_0m; // 94,000.0 USDT
        decimal fundingMicroBps = 80m;   // +0.80 bps baseline

        // 9-state Markov chain including bull/bear flag shakeout traps:
        // 0 = neutral consolidation
        // 1 = leveraged long build-up -> 41% full unwind (2), 51% shallow shakeout trap (7 -> 5), 8% neutral (0)
        // 2 = crowded-long deleveraging unwind
        // 3 = leveraged short build-up -> 41% full squeeze rebound (4), 51% shallow bounce trap (8 -> 6), 8% neutral (0)
        // 4 = crowded-short squeeze rebound
        // 5 = crowded-long blow-off continuation (stops out trapped early shorts)
        // 6 = crowded-short cascade continuation (stops out trapped early longs)
        // 7 = 3-5h bull-flag shakeout dip below EMA(12) that immediately rips into blow-off (5)
        // 8 = 3-5h bear-flag relief bounce above EMA(12) that immediately dumps into cascade (6)
        int regime = 0;
        int regimeRemaining = 16;

        for (int i = 1; i <= barCount; i++)
        {
            if (regimeRemaining <= 0)
            {
                int roll = NextRange(ref state, 100);
                if (regime == 7)
                {
                    regime = 5;
                    regimeRemaining = 10 + NextRange(ref state, 12);
                }
                else if (regime == 8)
                {
                    regime = 6;
                    regimeRemaining = 10 + NextRange(ref state, 12);
                }
                else if (regime == 1)
                {
                    if (roll < 41)
                    {
                        regime = 2;
                        regimeRemaining = 12 + NextRange(ref state, 14);
                    }
                    else if (roll < 92)
                    {
                        regime = 7;
                        regimeRemaining = 4 + NextRange(ref state, 3);
                    }
                    else
                    {
                        regime = 0;
                        regimeRemaining = 10 + NextRange(ref state, 12);
                    }
                }
                else if (regime == 3)
                {
                    if (roll < 41)
                    {
                        regime = 4;
                        regimeRemaining = 12 + NextRange(ref state, 14);
                    }
                    else if (roll < 92)
                    {
                        regime = 8;
                        regimeRemaining = 4 + NextRange(ref state, 3);
                    }
                    else
                    {
                        regime = 0;
                        regimeRemaining = 10 + NextRange(ref state, 12);
                    }
                }
                else
                {
                    if (roll < 40)
                    {
                        regime = 1;
                        regimeRemaining = 14 + NextRange(ref state, 12);
                    }
                    else if (roll < 78)
                    {
                        regime = 3;
                        regimeRemaining = 14 + NextRange(ref state, 12);
                    }
                    else
                    {
                        regime = 0;
                        regimeRemaining = 10 + NextRange(ref state, 14);
                    }
                }
            }

            regimeRemaining--;

            int driftTenths = regime switch
            {
                1 => 950 + NextRange(ref state, 1_250),      // +95 to +220 USDT/h long build-up
                2 => -(1_300 + NextRange(ref state, 1_650)), // -130 to -295 USDT/h deleveraging pullback
                3 => -(950 + NextRange(ref state, 1_200)),   // -95 to -215 USDT/h short build-up
                4 => 1_300 + NextRange(ref state, 1_700),    // +130 to +300 USDT/h short-covering rebound
                5 => 1_850 + NextRange(ref state, 2_300),    // +185 to +415 USDT/h blow-off squeeze (stops out shorts)
                6 => -(1_850 + NextRange(ref state, 2_300)), // -185 to -415 USDT/h capitulation cascade (stops out longs)
                7 => -(1_450 + NextRange(ref state, 1_350)), // brief dip below EMA(12) before blow-off
                8 => 1_450 + NextRange(ref state, 1_350),    // brief bounce above EMA(12) before cascade
                _ => NextRange(ref state, 1_401) - 700,
            };

            int noiseTenths = NextRange(ref state, 8_401) - 4_200; // [-420.0, +420.0] USDT hourly volatility
            decimal openTenths = closeTenths;
            closeTenths = Math.Max(20_000_0m, openTenths + driftTenths + noiseTenths);

            int upperWickTenths = 650 + NextRange(ref state, 3_600);
            int lowerWickTenths = 650 + NextRange(ref state, 3_600);
            decimal highTenths = Math.Max(openTenths, closeTenths) + upperWickTenths;
            decimal lowTenths = Math.Max(15_000_0m, Math.Min(openTenths, closeTenths) - lowerWickTenths);

            decimal volumeBtc = (220_000 + NextRange(ref state, 580_000)) / 1_000m;
            UnixNanos barTs = start.AddNanos(i * hourNanos);

            bars.Add(new Bar(
                series,
                perp.MakePrice(openTenths / 10m),
                perp.MakePrice(highTenths / 10m),
                perp.MakePrice(lowTenths / 10m),
                perp.MakePrice(closeTenths / 10m),
                perp.MakeQuantity(volumeBtc),
                barTs,
                barTs));

            decimal targetFundingMicroBps = regime switch
            {
                1 or 7 => 580m + NextRange(ref state, 240),    // +5.8 to +8.2 bps / 8h
                2 => 410m + NextRange(ref state, 190),         // remains positive early in unwind
                3 or 8 => -(510m + NextRange(ref state, 220)), // -5.1 to -7.3 bps / 8h
                4 => -(360m + NextRange(ref state, 170)),      // remains negative early in rebound
                5 => 740m + NextRange(ref state, 260),         // +7.4 to +10.0 bps / 8h blow-off crowding
                6 => -(660m + NextRange(ref state, 240)),      // -6.6 to -9.0 bps / 8h capitulation crowding
                _ => 35m + (NextRange(ref state, 151) - 75),
            };

            fundingMicroBps = Math.Round((fundingMicroBps * 0.62m) + (targetFundingMicroBps * 0.38m), 0, MidpointRounding.AwayFromZero);

            if (i % 8 == 0)
            {
                decimal rate = fundingMicroBps / 1_000_000m;
                UnixNanos fundingTs = barTs.AddNanos(1_000L);
                UnixNanos nextTs = barTs.AddNanos(eightHourNanos);
                funding.Add(new FundingRateUpdate(perp.Id, rate, nextTs, fundingTs, fundingTs));
            }
        }

        return (bars, funding);
    }

    private static ulong NextUInt64(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private static int NextRange(ref ulong state, int exclusiveMax) =>
        (int)(NextUInt64(ref state) % (ulong)exclusiveMax);
}
