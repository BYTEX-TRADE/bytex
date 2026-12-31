using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public sealed class BatchTwoVwapTests
{
    [Fact]
    public void Issue3550_OpenAndCloseStampedMidnightBarsBelongToTheirOwnSessions()
    {
        UnixNanos midnight = Make.Epoch2024.AddNanos(UnixNanos.NanosPerDay).FloorTo(UnixNanos.NanosPerDay);
        CurrencyPair pair = new(new InstrumentSpec
        {
            Id = Make.Instrument, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD, PricePrecision = 2, SizePrecision = 2,
            PriceIncrement = Price.Parse(".01"), SizeIncrement = Quantity.Parse(".01"),
        });
        foreach (bool onClose in new[] { true, false })
        {
            var vwap = new VolumeWeightedAveragePrice();
            vwap.Update(Make.Trade(10m, 1m, midnight.AddNanos(-UnixNanos.NanosPerSecond)));
            UnixNanos start = onClose ? midnight.AddNanos(-UnixNanos.NanosPerMinute) : midnight;
            var clock = new TestClock(start);
            List<Bar> received = [];
            var window = new TimeBarAggregator(pair, Make.CandleSeries, received.Add, clock, timestampOnClose: onClose);
            window.Start();
            window.HandleTradeTick(Make.Trade(30m, 1m, start.AddNanos(UnixNanos.NanosPerSecond)));
            foreach (var handler in clock.AdvanceTime(start.AddNanos(UnixNanos.NanosPerMinute))) { handler.Handle(); }
            Bar bar = Assert.Single(received);
            Assert.Equal(midnight, bar.EventTime);
            vwap.Update(bar);
            Assert.Equal(onClose ? 20m : 30m, vwap.Value);
        }
    }
}
