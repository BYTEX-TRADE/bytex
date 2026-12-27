using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Sireadell.FirstHighInAWeek.Tests;

/// <summary>The importer, without a network: the monthly files are made here and put where a finished download would be.</summary>
public sealed class BinanceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sireadell-" + Guid.NewGuid().ToString("N"));

    public BinanceTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Bar? Parse(string line)
    {
        CurrencyPair pair = Tool.Binance.Pair("BTCUSDT", "BTCUSDT", trades: false);
        return Tool.Binance.Parse(line, pair, new CandleSeries(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)), trades: false);
    }

    [Theory]
    [InlineData("1577836800000")] // milliseconds, as in the files up to 2024
    [InlineData("1577836800000000")] // microseconds, as in the files from 2025
    public void A_candle_is_stamped_at_the_end_of_its_hour(string open)
    {
        Bar bar = Parse(open + ",7195.24,7196.25,7175.46,7177.02,511.814901,1577840399999,3675856.5,7640,226.15,1624255.2,0")!.Value;

        Assert.Equal(new DateTime(2020, 1, 1, 1, 0, 0, DateTimeKind.Utc), bar.EventTime.ToDateTimeOffset().UtcDateTime);
        Assert.Equal((7195.24m, 7196.25m, 7175.46m, 7177.02m), (bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value));
        Assert.Equal(511.81490m, bar.Volume.Value);
    }

    [Fact]
    public void A_header_line_is_skipped() => Assert.Null(Parse("open_time,open,high,low,close,volume"));

    [Fact]
    public void A_file_that_matches_its_checksum_is_imported_and_a_missing_hour_is_listed()
    {
        Save(Line(0), Line(1), Line(3));

        Assert.Equal(0, Import());
        Assert.Equal(["2020-01-01 03:00"], File.ReadAllLines(Path.Combine(_folder, "BTCUSDT.missing-hours.txt")));
        Assert.Single(File.ReadAllLines(Path.Combine(_folder, "BTCUSDT.sha256")));
    }

    [Fact]
    public void A_file_that_does_not_match_its_checksum_is_refused()
    {
        Save(Line(0), Line(1));
        File.WriteAllText(Zip + ".CHECKSUM", new string('0', 64) + "  BTCUSDT-1h-2020-01.zip");

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => Import());
        Assert.Contains("does not match", e.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_folder, "BTCUSDT.sha256")));
    }

    private string Zip => Path.Combine(_folder, "BTCUSDT-1h-2020-01.zip");

    private static string Line(int hour) => $"{1577836800000L + (hour * 3_600_000L)},100.00,110.00,90.00,105.00,1.50000,0,0,0,0,0,0";

    private void Save(params string[] lines)
    {
        using (ZipArchive zip = ZipFile.Open(Zip, ZipArchiveMode.Create))
        using (StreamWriter writer = new(zip.CreateEntry("BTCUSDT-1h-2020-01.csv").Open(), new UTF8Encoding(false)))
        {
            foreach (string line in lines)
            {
                writer.WriteLine(line);
            }
        }

        File.WriteAllText(Zip + ".CHECKSUM", Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Zip))) + "  BTCUSDT-1h-2020-01.zip");
    }

    private int Import() => Tool.Binance.Run(new Dictionary<string, string>
    {
        ["symbol"] = "BTCUSDT",
        ["from"] = "2020-01",
        ["to"] = "2020-01",
        ["out"] = _folder,
        ["catalog"] = Path.Combine(_folder, "catalog"),
    });
}
