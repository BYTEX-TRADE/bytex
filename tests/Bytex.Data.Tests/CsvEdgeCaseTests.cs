using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Data;
using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

// Why (R9.9): a line was split on the separator, so any field containing one shifted every column after it - and
// quoting a field is exactly what a writer does when it contains a separator. It did not fail: the row still parsed,
// into a price taken from something that was never a price.
//
// And a file whose first line is already data could not be read at all, which is most of what an exchange hands out
// of its own archive.
public sealed class CsvEdgeCaseTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_separator_inside_a_quoted_field_does_not_shift_the_columns()
    {
        // The failure this prevents is silent: without quoting honoured, "Bitcoin, spot" becomes two fields and the
        // close price is read from the volume column.
        string path = _temp.WriteLines(
            "bars.csv",
            "timestamp,name,open,high,low,close,volume",
            "2026-09-27T00:00:00Z,\"Bitcoin, spot\",100.0,110.0,90.0,105.0,12.5");

        Bar bar = Assert.Single(CsvLoader.LoadBars(path, TestInstruments.BtcUsdt(), Sample.BtcMinute));

        Assert.Equal(105.0m, bar.Close.Value);
        Assert.Equal(12.5m, bar.Volume.Value);
    }

    [Fact]
    public void A_doubled_quote_inside_a_quoted_field_is_one_quote()
    {
        // What every writer of these files means by it, and the reason trimming the outer quotes is not enough:
        // asserted through a loaded row rather than through the splitter, so it is the behaviour that is pinned.
        string path = _temp.WriteLines(
            "quoted.csv",
            "timestamp,name,open,high,low,close,volume",
            "2026-09-27T00:00:00Z,\"say \"\"hi\"\", and, again\",100.0,110.0,90.0,105.0,12.5");

        Bar bar = Assert.Single(CsvLoader.LoadBars(path, TestInstruments.BtcUsdt(), Sample.BtcMinute));

        Assert.Equal(105.0m, bar.Close.Value);
        Assert.Equal(12.5m, bar.Volume.Value);
    }

    [Fact]
    public void A_file_with_no_header_is_read_by_position()
    {
        // A headerless file has no names to match, so the columns are their own positions and the caller says which
        // is which. Inventing names would only move the guess somewhere less visible.
        string path = _temp.WriteLines(
            "headerless.csv",
            "2026-09-27T00:00:00Z,100.0,110.0,90.0,105.0,12.5",
            "2026-09-27T00:01:00Z,105.0,115.0,95.0,110.0,3.5");

        IReadOnlyList<Bar> bars = CsvLoader.LoadBars(
            path,
            TestInstruments.BtcUsdt(),
            Sample.BtcMinute,
            new CsvColumns
            {
                HasHeader = false,
                Timestamp = "0",
                Open = "1",
                High = "2",
                Low = "3",
                Close = "4",
                Volume = "5",
            });

        Assert.Equal(2, bars.Count);
        Assert.Equal(105.0m, bars[0].Close.Value);
        Assert.Equal(110.0m, bars[1].Close.Value);
    }

    [Fact]
    public void A_header_is_still_the_default()
    {
        // The change must not move ground under files that already work.
        string path = _temp.WriteLines(
            "bars.csv",
            "timestamp,open,high,low,close,volume",
            "2026-09-27T00:00:00Z,100.0,110.0,90.0,105.0,12.5");

        Assert.Single(CsvLoader.LoadBars(path, TestInstruments.BtcUsdt(), Sample.BtcMinute));
    }

    [Fact]
    public void A_blank_volume_cell_means_zero_volume_like_a_missing_column()
    {
        // The optional columns already have defaults for when they are not there at all, and a short row reads the
        // same way. A row that ends in a separator - which is how a writer says "nothing here" - must not be the
        // one spelling of absent that crashes the load.
        string path = _temp.WriteLines(
            "bars.csv",
            "timestamp,open,high,low,close,volume",
            "2026-09-27T00:00:00Z,100.0,110.0,90.0,105.0,",
            "2026-09-27T00:01:00Z,105.0,115.0,95.0,110.0, ");

        IReadOnlyList<Bar> bars = CsvLoader.LoadBars(path, TestInstruments.BtcUsdt(), Sample.BtcMinute);

        Assert.Equal(2, bars.Count);
        Assert.All(bars, bar => Assert.Equal(0m, bar.Volume.Value));
    }

    [Fact]
    public void Blank_quote_size_cells_default_to_one_like_missing_columns()
    {
        string path = _temp.WriteLines(
            "quotes.csv",
            "timestamp,bid,ask,bid_size,ask_size",
            "2026-09-27T00:00:00Z,100.0,100.5,,");

        QuoteTick quote = Assert.Single(CsvLoader.LoadQuoteTicks(path, TestInstruments.BtcUsdt()));

        Assert.Equal(1m, quote.BidSize.Value);
        Assert.Equal(1m, quote.AskSize.Value);
    }

    [Fact]
    public void Blank_trade_side_and_id_cells_are_numbered_like_missing_columns()
    {
        string path = _temp.WriteLines(
            "trades.csv",
            "timestamp,price,size,side,trade_id",
            "2026-09-27T00:00:00Z,100.0,1.5,,",
            "2026-09-27T00:01:00Z,101.0,2.5,buy,");

        IReadOnlyList<TradeTick> trades = CsvLoader.LoadTradeTicks(path, TestInstruments.BtcUsdt());

        Assert.Equal(2, trades.Count);
        Assert.Equal(AggressorSide.None, trades[0].Aggressor);
        Assert.Equal("1", trades[0].TradeId.Value);
        Assert.Equal(AggressorSide.Buyer, trades[1].Aggressor);
        Assert.Equal("2", trades[1].TradeId.Value);
    }
}
