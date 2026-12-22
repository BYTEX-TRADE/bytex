using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Primitives;
using ListingFade.Tool;
using Xunit;

namespace ListingFade.Tests;

public sealed class ToolTests
{
    [Fact]
    public void Settlements_are_summed_at_the_midnight_that_ends_their_day()
    {
        (UnixNanos, decimal)[] settlements = [(At("01T08"), 0.1m), (At("01T16"), 0.2m), (At("02T00"), 0.4m), (At("02T04"), -1m)];

        Assert.Equal([(At("02T00"), 0.7m), (At("03T00"), -1m)], Prepare.PerDay(settlements));

        static UnixNanos At(string dayAndHour) => UnixNanos.Parse($"2025-01-{dayAndHour}:00:00Z");
    }

    [Fact]
    public void Untraded_candles_are_dropped_from_the_end_only()
    {
        Candle[] candles = new decimal[] { 5m, 0m, 7m, 0m, 0m }.Select((volume, hour) => new Candle(Market.Hour(hour), 1m, 1m, 1m, 1m, volume)).ToArray();

        Assert.Equal(candles[..3], Prepare.WithoutHaltedTail(candles));
    }

    [Fact]
    public void A_candle_is_known_when_it_closes_not_when_it_opens()
    {
        // The archive stamps a candle with its opening time. Keeping that stamp would show the strategy each close an hour early.
        string cache = Directory.CreateTempSubdirectory("listing-fade-").FullName;
        try
        {
            Write("AAAUSDT-1h-2025-01.zip", "open_time,open,high,low,close,volume\n1735689600000,1.10,1.40,1.00,1.20,500\n");
            Write("AAAUSDT-fundingRate-2025-01.zip", "1735718400004,8,-0.00010000\n");
            Archive archive = new(cache);
            Window window = new("holdout", "listing", 35, "AAAUSDT", "AAAUSDT", ["2025-01"], ["2025-01"], string.Empty);

            Assert.Equal(new Candle(UnixNanos.Parse("2025-01-01T01:00:00Z"), 1.1m, 1.4m, 1m, 1.2m, 500m), Assert.Single(archive.Candles(window)));
            Assert.Equal((UnixNanos.Parse("2025-01-01T08:00:00Z"), -0.0001m), Assert.Single(archive.Funding(window)));
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }

        void Write(string name, string csv)
        {
            using ZipArchive zip = ZipFile.Open(Path.Combine(cache, name), ZipArchiveMode.Create);
            using StreamWriter writer = new(zip.CreateEntry("data.csv").Open());
            writer.Write(csv);
        }
    }

    [Fact]
    public void A_file_that_differs_from_its_pin_is_refused_and_removed()
    {
        string cache = Directory.CreateTempSubdirectory("listing-fade-").FullName;
        try
        {
            string candles = Path.Combine(cache, "AAAUSDT-1h-2025-01.zip");
            string funding = Path.Combine(cache, "AAAUSDT-fundingRate-2025-01.zip");
            File.WriteAllBytes(candles, [1, 2]);
            File.WriteAllBytes(funding, [3]);
            Window window = new("holdout", "listing", 35, "AAAUSDT", "AAAUSDT", ["2025-01"], ["2025-01"], Convert.ToHexStringLower(SHA256.HashData([1, 2, 3])));
            Archive archive = new(cache);
            archive.Check(window);

            File.WriteAllBytes(funding, [4]);
            Assert.Throws<InvalidDataException>(() => archive.Check(window));
            Assert.False(File.Exists(funding));
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }
    }

    [Fact]
    public void The_engine_cap_on_open_positions_leaves_room_for_every_name_and_the_hedge()
    {
        // A fixed cap once refused every short past the tenth and made "20 names" look the same as 10.
        Assert.Equal(11, EngineCap());
        Assert.Equal(21, EngineCap("--param", "maxNames=20"));

        static int EngineCap(params string[] args) => JsonNode.Parse(Prepare.Configuration("test", "none", ["AAAUSDT-PERP"], Options.Parse(args)))!
            ["engine"]!["tradingRuntime"]!["orderPolicy"]!["limits"]!["maxOpenPositions"]!.GetValue<int>();
    }

    [Theory]
    [InlineData("--param", "waitDays=3.5")]
    [InlineData("--param", "waitDay=3")]
    [InlineData("--taker-fees", "0.005")]
    public void A_variation_that_cannot_be_applied_is_refused(params string[] args) =>
        Assert.Throws<ArgumentException>(() => Prepare.Configuration("test", "none", ["AAAUSDT-PERP"], Options.Parse(args)));

    [Fact]
    public void Evidence_is_counted_by_month_not_by_trade()
    {
        // Ten copies of the same two months are still two observations.
        (string, double)[] twoMonths = [("2025-01", 1.0), ("2025-02", 3.0)];
        double once = Report.ClusteredT(twoMonths);

        Assert.Equal(2.0, once, precision: 9);
        Assert.Equal(once, Report.ClusteredT(Enumerable.Repeat(twoMonths, 10).SelectMany(v => v)), precision: 9);
    }
}
