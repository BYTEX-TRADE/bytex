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
    public void A_row_wider_than_its_header_cannot_shift_the_trade_price_and_size()
    {
        const string header = "timestamp,trade_id,price,size";
        var instrument = TestInstruments.BtcUsdt();
        string valid = _temp.WriteLines("quoted.csv", header, "2024-01-01T00:00:00Z,\"venue,123\",42500,0.125");
        var trade = Assert.Single(CsvLoader.LoadTradeTicks(valid, instrument));
        Assert.Equal("venue,123", trade.TradeId.Value);
        Assert.Equal(42500m, trade.Price.Value);
        Assert.Equal(0.125m, trade.Size.Value);

        string shifted = _temp.WriteLines("shifted.csv", header, "2024-01-01T00:00:00Z,venue,123,42500,0.125");
        Assert.Throws<FormatException>(() => CsvLoader.LoadTradeTicks(shifted, instrument));
    }

    [Fact]
    public void Duplicate_column_names_cannot_hide_a_different_price()
    {
        string path = _temp.WriteLines("ambiguous.csv", "timestamp,Last,size,LAST", "2024-01-01T00:00:00Z,100,1,1");
        Assert.Throws<FormatException>(() => CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt(), new CsvColumns { Price = "last" }));
    }
}
