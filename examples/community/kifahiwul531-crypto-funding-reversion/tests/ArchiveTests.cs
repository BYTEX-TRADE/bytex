using System.Globalization;
using Bytex.Community.FundingReversion.Prep;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.FundingReversion.Tests;

public sealed class ArchiveTests
{
    private const string _prices = "open_time,open,high,low,close,volume,close_time,quote_volume,count,taker_buy_volume,taker_buy_quote_volume,ignore\n";
    private const string _rates = "calc_time,funding_interval_hours,last_funding_rate\n";
    private const string _first = "1735689600000,99999.9,100002.1,99999.0,100000.1,1.234,1735693199999,0,1,0,0,0";

    [Fact]
    public void DecimalParsingAndMillisecondStampsSurviveCommaDecimalCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = ".";
        try
        {
            CultureInfo.CurrentCulture = culture;
            Bar bar = Binance2025.Bars(new StringReader(_prices + _first), 1).First();
            Assert.Equal(100_000.1m, bar.Close.Value);
            Assert.Equal(1.234m, bar.Volume.Value);
            Assert.Equal(UnixNanos.Parse("2025-01-01T00:59:59.999Z"), bar.EventTime);
            Assert.Equal(bar.EventTime, bar.CreatedTime);
            var csv = new StringReader(_rates + "1735689600015,8,-1.4E-7");
            FundingRateUpdate settlement = Binance2025.Funding(csv, 1).First();
            Assert.Equal(-0.00000014m, settlement.Rate);
            Assert.Equal(UnixNanos.Parse("2025-01-01T00:00:00.015Z"), settlement.EventTime);
            Assert.Equal(settlement.EventTime, settlement.CreatedTime);
            Assert.Null(settlement.NextFundingTime);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData("1735689600000", "1735693200000")]
    [InlineData("1735693199999", "1735693200000")]
    [InlineData("100002.1", "100000.0")]
    [InlineData("99999.9", "99999.99")]
    [InlineData("99999.0", "0.0")]
    [InlineData("1.234", "0.0009")]
    [InlineData("1.234", "-1")]
    public void KlinesCannotBeSilentlyRoundedOrRetimed(string from, string to)
    {
        var csv = new StringReader(_prices + _first.Replace(from, to, StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => Binance2025.Bars(csv, 1).First());
    }

    [Theory]
    [InlineData("1735689600000,4,0.0001")]
    [InlineData("1735718400000,8,0.0001")]
    [InlineData("1735689600000,8,-1.1")]
    [InlineData("1735689600000,8,0,0001")]
    public void InvalidFundingRowsFailClosed(string row)
    {
        Assert.Throws<InvalidDataException>(() => Binance2025.Funding(new StringReader(_rates + row), 1).First());
    }

    [Fact]
    public void MissingDuplicateOrExtraSettlementsFailTheMonth()
    {
        string[] rows = [.. Enumerable.Range(0, 84).Select(i =>
            string.Create(CultureInfo.InvariantCulture, $"{1738368000000L + 28_800_000L * i},8,0.0001"))];
        static FundingRateUpdate[] Parse(IEnumerable<string> lines) =>
            Binance2025.Funding(new StringReader(_rates + string.Join('\n', lines)), 2).ToArray();

        Assert.Equal(84, Parse(rows).Length);
        Assert.Throws<InvalidDataException>(() => Parse(rows.SkipLast(1)));
        Assert.Throws<InvalidDataException>(() => Parse(rows.Prepend(rows[0])));
        Assert.Throws<InvalidDataException>(() => Parse(rows.Append(rows[^1])));
        Assert.Throws<InvalidDataException>(() => Binance2025.Bars(new StringReader(_prices + _first), 1).ToArray());
        Assert.Throws<InvalidDataException>(() => Binance2025.Bars(new StringReader("wrong schema"), 1).First());
    }
}
