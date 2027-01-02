using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data.Tests.Support;
using Xunit;

namespace Bytex.Data.Tests;

public sealed class CsvTickLoaderExtraTests : IDisposable
{
    private const long Jan1 = 1_704_067_200_000_000_000L;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Crossed_quote_is_rejected()
    {
        string path = _temp.WriteLines(
            "quotes.csv",
            "timestamp,bid,ask,bid_size,ask_size",
            "2024-01-01T00:00:00Z,42000.11,42000.10,1.0,1.0");

        FormatException error = Assert.Throws<FormatException>(() =>
            CsvLoader.LoadQuoteTicks(path, TestInstruments.BtcUsdt()));

        Assert.Contains("Crossed quote", error.Message);
    }

    [Fact]
    public void Non_positive_quote_price_is_rejected()
    {
        string path = _temp.WriteLines(
            "quotes.csv",
            "timestamp,bid,ask,bid_size,ask_size",
            "2024-01-01T00:00:00Z,0,42000.11,1.0,1.0");

        FormatException error = Assert.Throws<FormatException>(() =>
            CsvLoader.LoadQuoteTicks(path, TestInstruments.BtcUsdt()));

        Assert.Contains("Non-positive quote price", error.Message);
    }

    [Fact]
    public void Unknown_trade_side_is_rejected()
    {
        string path = _temp.WriteLines(
            "trades.csv",
            "timestamp,price,size,side",
            "2024-01-01T00:00:00Z,42000.55,0.12345,bogus");

        FormatException error = Assert.Throws<FormatException>(() =>
            CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt()));

        Assert.Contains("Unknown trade side", error.Message);
    }

    [Fact]
    public void Non_positive_trade_price_is_rejected()
    {
        string path = _temp.WriteLines(
            "trades.csv",
            "timestamp,price,size,side",
            "2024-01-01T00:00:00Z,0,0.12345,buy");

        FormatException error = Assert.Throws<FormatException>(() =>
            CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt()));

        Assert.Contains("Non-positive trade price", error.Message);
    }
}
