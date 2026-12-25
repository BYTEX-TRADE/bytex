using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

public sealed class CsvIntegrityTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("volume")]
    [InlineData("bid")]
    [InlineData("ask")]
    [InlineData("side")]
    [InlineData("id")]
    public void An_explicit_column_mapping_must_exist(string field)
    {
        string path = _temp.WriteLines("mapped.csv", "timestamp,open,high,low,close,bid,ask,price,size",
            "2024-01-01T00:00:00Z,10,12,9,11,10,11,10,1");
        var instrument = TestInstruments.BtcUsdt();
        var error = Assert.Throws<FormatException>(() =>
        {
            switch (field)
            {
                case "volume":
                    CsvLoader.LoadBars(path, instrument, Sample.BtcMinute, new CsvColumns { Volume = "missing" });
                    break;
                case "bid":
                case "ask":
                    CsvLoader.LoadQuoteTicks(path, instrument, field == "bid"
                        ? new CsvColumns { BidSize = "missing" } : new CsvColumns { AskSize = "missing" });
                    break;
                default:
                    CsvLoader.LoadTradeTicks(path, instrument, field == "id"
                        ? new CsvColumns { TradeId = "missing" } : new CsvColumns { Side = "missing" });
                    break;
            }
        });
        Assert.Contains("missing", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"abcdef")]
    [InlineData("abc\"def\"")]
    [InlineData("\"abc\"def")]
    public void Invalid_quotes_never_change_the_shape_of_a_trade(string id)
    {
        var path = _temp.WriteLines("bad.csv", "timestamp,price,size,trade_id", $"2024-01-01T00:00:00Z,100,1,{id}");
        Assert.Throws<FormatException>(() => CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt()));
    }

    [Theory]
    [InlineData("1704067200000")]
    [InlineData("  +1704067200000000000 ")]
    public void Epoch_numbers_are_not_dates_in_an_iso_column(string text) =>
        Assert.Throws<FormatException>(() => CsvLoader.ParseTimestamp(text, "iso"));

    [Fact]
    public void Decimal_comma_preserves_nanoseconds_before_the_next_second()
    {
        var path = _temp.WriteLines("comma.csv", "timestamp,price,size,trade_id", "2024-01-01T00:00:01Z,100,1,B",
            "\"2024-01-01T00:00:00,999999999Z\",99,1,A");
        var trades = CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt());
        Assert.Equal("A", trades[0].TradeId.Value);
        Assert.Equal(1L, trades[1].EventTime.Value - trades[0].EventTime.Value);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public void Embedded_newlines_stay_inside_the_quoted_identifier(string newline)
    {
        string id = $"left{newline}2024-01-01T00:00:01Z,999,1,right";
        string path = _temp.WriteText("newline.csv", $"timestamp,price,size,trade_id{newline}" +
            $"2024-01-01T00:00:00Z,100,1,\"{id}\"{newline}2024-01-01T00:00:02Z,101,2,B");
        var trades = CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt());
        Assert.Equal(2, trades.Count);
        Assert.Equal(id, trades[0].TradeId.Value);
        Assert.Equal("B", trades[1].TradeId.Value);
    }

    [Fact]
    public void Generated_ids_skip_every_real_id_including_later_rows()
    {
        const string row = "2024-01-01T00:00:00Z,100,1";
        string path = _temp.WriteLines("ragged.csv", "timestamp,price,size,trade_id", row, row + ",1", row, row + ",3");
        var trades = CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt());
        Assert.Equal(new[] { "2", "1", "4", "3" }, trades.Select(t => t.TradeId.Value));
    }

    [Fact]
    public void Duplicate_column_names_cannot_hide_a_different_price()
    {
        string path = _temp.WriteLines("ambiguous.csv", "timestamp,Last,size,LAST", "2024-01-01T00:00:00Z,100,1,1");
        Assert.Throws<FormatException>(() => CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt(), new CsvColumns { Price = "last" }));
    }

    [Fact]
    public void Explicitly_mapped_optional_columns_tolerate_ragged_rows_but_still_fail_when_absent_from_header()
    {
        var instrument = TestInstruments.BtcUsdt();
        string headered = _temp.WriteLines(
            "ragged_mapped.csv",
            "timestamp,price,size,aggressor,id",
            "2024-01-01T00:00:00Z,100,1,buy,T-1",
            "2024-01-01T00:00:01Z,101,2");
        var trades = CsvLoader.LoadTradeTicks(headered, instrument, new CsvColumns { Side = "aggressor", TradeId = "id" });
        Assert.Equal(2, trades.Count);
        Assert.Equal("T-1", trades[0].TradeId.Value);
        Assert.Equal(Bytex.Core.Model.AggressorSide.None, trades[1].Aggressor);
        Assert.Equal("1", trades[1].TradeId.Value);

        string headerless = _temp.WriteLines(
            "ragged_headerless.csv",
            "2024-01-01T00:00:00Z,10,12,9,11,5",
            "2024-01-01T00:00:01Z,11,13,10,12");
        var bars = CsvLoader.LoadBars(headerless, instrument, Sample.BtcMinute, new CsvColumns
        {
            HasHeader = false,
            Timestamp = "0",
            Open = "1",
            High = "2",
            Low = "3",
            Close = "4",
            Volume = "5",
        });
        Assert.Equal(new[] { 5m, 0m }, bars.Select(b => b.Volume.Value));

        string headerOnly = _temp.WriteLines("header_only.csv", "timestamp,open,high,low,close");
        Assert.Throws<FormatException>(() => CsvLoader.LoadBars(headerOnly, instrument, Sample.BtcMinute, new CsvColumns { Volume = "missing_vol" }));
    }
}
