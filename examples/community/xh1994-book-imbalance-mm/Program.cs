using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Xh1994.BookImbalanceMm;

internal static class Program
{
    private const int DefaultSnapshots = 3_360; // 7 days at 3-minute L2 snapshots
    private const ulong DefaultSeed = 20_261_223UL;

    private static int Main(string[] args)
    {
        string command = args.Length > 0 ? args[0] : "write-catalog";
        if (!string.Equals(command, "write-catalog", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Usage: dotnet run --project examples/community/xh1994-book-imbalance-mm -- write-catalog [path] [snapshots] [seed]");
            return 1;
        }

        string path = args.Length > 1 ? args[1] : "./catalog-book-imbalance";
        int snapshots = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : DefaultSnapshots;
        ulong seed = args.Length > 3 ? ulong.Parse(args[3], CultureInfo.InvariantCulture) : DefaultSeed;

        Venue venue = new("SIM");
        CurrencyPair instrument = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSDT"), venue),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC,
            QuoteCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 6,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.000001m, 6),
            MinQuantity = new Quantity(0.001000m, 6),
            MakerFee = 0.0002m,
            TakerFee = 0.0005m,
        });

        (List<OrderBookDelta> deltas, List<TradeTick> trades) = GenerateMicrostructureStream(instrument, snapshots, seed);

        MarketArchive catalog = new(path);
        catalog.WriteInstrumentsAsync([instrument]).GetAwaiter().GetResult();
        catalog.WriteOrderBookDeltasAsync(deltas).GetAwaiter().GetResult();
        catalog.WriteTradeTicksAsync(trades).GetAwaiter().GetResult();

        IReadOnlyList<CatalogProblem> problems = catalog.Check();
        if (problems.Count > 0)
        {
            Console.Error.WriteLine($"Catalog check reported {problems.Count} problem(s): {problems[0]}");
            return 2;
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Wrote {instrument.Id}, {deltas.Count} L2 order-book deltas ({snapshots} 5-level snapshots), and {trades.Count} trade ticks (seed={seed}) to {catalog.RootPath}"));
        return 0;
    }

    /// <summary>
    /// Platform-independent integer SplitMix64 microstructure generator producing 5-level L2 book snapshots
    /// and stochastic aggressor trade prints across balanced, genuine accumulation, genuine distribution,
    /// wide-spread shock, and spoofed-bid toxic seller sweep (passive adverse-selection) regimes.
    /// </summary>
    private static (List<OrderBookDelta> Deltas, List<TradeTick> Trades) GenerateMicrostructureStream(
        CurrencyPair instrument,
        int snapshots,
        ulong seed)
    {
        ulong state = seed;
        List<OrderBookDelta> deltas = new(snapshots * 11);
        List<TradeTick> trades = new(snapshots * 2);

        UnixNanos baseTime = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero));
        const long stepNanos = 180_000_000_000L; // 3 minutes per L2 update across 7 UTC days
        const long print1OffsetNanos = 45_000_000_000L;
        const long print2OffsetNanos = 115_000_000_000L;

        decimal midCents = 96_000_00m; // 96,000.00 USDT expressed in 0.01 USDT ticks
        ulong sequence = 0UL;
        ulong orderId = 1_000UL;
        long tradeSeq = 1L;

        // Macro order-flow toxicity regime (0 = normal two-sided market, 1 = elevated informed-sweep session)
        int macroToxicity = 0;
        int macroRemaining = 480;

        // Local L2 microstructure state:
        // 0 = balanced two-sided flow
        // 1 = genuine buy accumulation
        // 2 = genuine sell distribution
        // 3 = wide-spread volatility vacuum (spread > MaxSpreadTicks)
        // 4 = spoofed bid-wall / toxic seller sweep (heavy visible bids swept downward by informed sellers)
        int regime = 0;
        int regimeRemaining = 16;
        decimal queuedImpulseCents = 0m;

        for (int i = 0; i < snapshots; i++)
        {
            if (macroRemaining <= 0)
            {
                macroToxicity = NextRange(ref state, 100) < 38 ? 1 : 0;
                macroRemaining = 480; // 24h UTC session toxicity regime
            }

            macroRemaining--;

            if (regimeRemaining <= 0)
            {
                int roll = NextRange(ref state, 100);
                if (macroToxicity == 1)
                {
                    if (roll < 22)
                    {
                        regime = 1;
                        regimeRemaining = 14 + NextRange(ref state, 15);
                    }
                    else if (roll < 48)
                    {
                        regime = 4; // elevated spoofed-bid adverse-selection sweeps
                        regimeRemaining = 5 + NextRange(ref state, 6);
                    }
                    else if (roll < 76)
                    {
                        regime = 2;
                        regimeRemaining = 14 + NextRange(ref state, 16);
                    }
                    else if (roll < 88)
                    {
                        regime = 3;
                        regimeRemaining = 6 + NextRange(ref state, 8);
                    }
                    else
                    {
                        regime = 0;
                        regimeRemaining = 12 + NextRange(ref state, 14);
                    }
                }
                else
                {
                    if (roll < 36)
                    {
                        regime = 1;
                        regimeRemaining = 16 + NextRange(ref state, 18);
                    }
                    else if (roll < 41)
                    {
                        regime = 4; // baseline spoofed-bid adverse-selection sweeps
                        regimeRemaining = 4 + NextRange(ref state, 5);
                    }
                    else if (roll < 72)
                    {
                        regime = 2;
                        regimeRemaining = 15 + NextRange(ref state, 17);
                    }
                    else if (roll < 83)
                    {
                        regime = 3;
                        regimeRemaining = 6 + NextRange(ref state, 8);
                    }
                    else
                    {
                        regime = 0;
                        regimeRemaining = 14 + NextRange(ref state, 16);
                    }
                }
            }

            regimeRemaining--;

            int noiseCents = NextRange(ref state, 3_201) - 1_600; // [-16.00, +16.00] USDT step volatility
            if (regime == 3)
            {
                noiseCents *= 5; // wide-spread shock burst
            }

            decimal realizedMove = Math.Round(queuedImpulseCents * 0.46m, 0, MidpointRounding.AwayFromZero) + noiseCents;
            queuedImpulseCents -= Math.Round(queuedImpulseCents * 0.46m, 0, MidpointRounding.AwayFromZero);
            midCents = Math.Max(10_000_00m, midCents + realizedMove);

            int halfSpreadCents = regime == 3
                ? 75 + NextRange(ref state, 85) // 1.50 - 3.20 USDT spread (exceeds MaxSpreadTicks=120)
                : 6 + NextRange(ref state, 16); // 0.12 - 0.42 USDT spread

            decimal bestBidCents = midCents - halfSpreadCents;
            decimal bestAskCents = midCents + halfSpreadCents;

            UnixNanos ts = baseTime.AddNanos(i * stepNanos);
            sequence++;
            deltas.Add(OrderBookDelta.Clear(instrument.Id, sequence, ts, ts));

            decimal totalBidMicros = 0m;
            decimal totalAskMicros = 0m;

            for (int level = 0; level < 5; level++)
            {
                decimal bidPrice = (bestBidCents - (level * (5 + level) * 10m)) / 100m;
                long baseBidMicros = 220_000L + (level * 85_000L) + NextRange(ref state, 180_000);
                if (regime is 1 or 4)
                {
                    // Both genuine accumulation (1) and spoofed bid-wall traps (4) display heavy visible bid depth.
                    baseBidMicros = (baseBidMicros * (195L + NextRange(ref state, 70))) / 100L;
                }
                else if (regime == 2)
                {
                    baseBidMicros = (baseBidMicros * (52L + NextRange(ref state, 24))) / 100L;
                }

                totalBidMicros += baseBidMicros;
                orderId++;
                BookOrder bidOrder = new(
                    OrderSide.Buy,
                    instrument.MakePrice(bidPrice),
                    instrument.MakeQuantity(baseBidMicros / 1_000_000m),
                    orderId);
                deltas.Add(new OrderBookDelta(instrument.Id, BookAction.Add, bidOrder, RecordFlags.Snapshot, sequence, ts, ts));
            }

            for (int level = 0; level < 5; level++)
            {
                decimal askPrice = (bestAskCents + (level * (5 + level) * 10m)) / 100m;
                long baseAskMicros = 220_000L + (level * 85_000L) + NextRange(ref state, 180_000);
                if (regime == 2)
                {
                    baseAskMicros = (baseAskMicros * (195L + NextRange(ref state, 70))) / 100L;
                }
                else if (regime is 1 or 4)
                {
                    baseAskMicros = (baseAskMicros * (54L + NextRange(ref state, 24))) / 100L;
                }

                totalAskMicros += baseAskMicros;
                orderId++;
                RecordFlags flags = level == 4 ? RecordFlags.Snapshot | RecordFlags.Last : RecordFlags.Snapshot;
                BookOrder askOrder = new(
                    OrderSide.Sell,
                    instrument.MakePrice(askPrice),
                    instrument.MakeQuantity(baseAskMicros / 1_000_000m),
                    orderId);
                deltas.Add(new OrderBookDelta(instrument.Id, BookAction.Add, askOrder, flags, sequence, ts, ts));
            }

            decimal imbalance = (totalBidMicros - totalAskMicros) / (totalBidMicros + totalAskMicros);
            if (regime == 4)
            {
                // Toxic sweep: spoofed bids pull after attracting passive buyers, driving mid sharply lower.
                queuedImpulseCents -= 2_400m + NextRange(ref state, 2_150);
            }
            else
            {
                // Short-horizon multi-level order-book pressure alongside idiosyncratic step noise.
                queuedImpulseCents += Math.Round(imbalance * 1_560m, 0, MidpointRounding.AwayFromZero);
            }

            decimal bestBid = bestBidCents / 100m;
            decimal bestAsk = bestAskCents / 100m;

            // Stochastic aggressor prints modeling passive adverse selection:
            // Informed sellers disproportionately hit the bid in toxic sweeps (4) compared to benign accumulation (1).
            int sellerPrintProb = regime switch
            {
                4 => 90,
                2 => 80,
                1 => 70,
                3 => 52,
                _ => 66,
            };
            if (NextRange(ref state, 100) < sellerPrintProb)
            {
                UnixNanos t1 = ts.AddNanos(print1OffsetNanos);
                long sellerPrintMicros = 340_000L + NextRange(ref state, 500_000);
                if (regime == 4)
                {
                    sellerPrintMicros += 320_000L;
                }

                trades.Add(new TradeTick(
                    instrument.Id,
                    instrument.MakePrice(bestBid),
                    instrument.MakeQuantity(sellerPrintMicros / 1_000_000m),
                    AggressorSide.Seller,
                    new TradeId(tradeSeq.ToString(CultureInfo.InvariantCulture)),
                    t1,
                    t1));
                tradeSeq++;
            }

            int buyerPrintProb = regime switch
            {
                1 => 88,
                4 => 32,
                2 => 46,
                3 => 52,
                _ => 66,
            };
            if (NextRange(ref state, 100) < buyerPrintProb)
            {
                UnixNanos t2 = ts.AddNanos(print2OffsetNanos);
                long buyerPrintMicros = 320_000L + NextRange(ref state, 520_000);
                if (regime == 1)
                {
                    buyerPrintMicros += 360_000L;
                }

                trades.Add(new TradeTick(
                    instrument.Id,
                    instrument.MakePrice(bestAsk),
                    instrument.MakeQuantity(buyerPrintMicros / 1_000_000m),
                    AggressorSide.Buyer,
                    new TradeId(tradeSeq.ToString(CultureInfo.InvariantCulture)),
                    t2,
                    t2));
                tradeSeq++;
            }
        }

        return (deltas, trades);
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
