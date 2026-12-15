using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data.Tests.Support;
using Parquet.Serialization;
using Parquet.Serialization.Attributes;

namespace Bytex.Data.Tests;

// A funding rate is stored as a raw decimal (not a Price rounded to a precision), so whatever scale the venue sent is
// the scale the catalog has to keep. Parquet.Net writes an unannotated decimal property as DECIMAL(38,18), which
// silently truncates every digit past the 18th decimal place.
public sealed class CatalogFundingRateScaleTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task A_kraken_hourly_relative_funding_rate_below_1e5_round_trips_exactly()
    {
        // Kraken Futures publishes relativeFundingRate as a 14-significant-digit float (see the fixture in
        // KrakenPayloads: 1.1795815277778e-05). The adapters read it with JsonElement.GetDecimal. Any hourly rate
        // smaller than 1e-5 in that format has 19 or more decimal places.
        using JsonDocument payload = JsonDocument.Parse("""{"relativeFundingRate":6.0681378333333e-06}""");
        decimal rate = payload.RootElement.GetProperty("relativeFundingRate").GetDecimal();
        Assert.Equal(0.0000060681378333333m, rate);

        FundingRateUpdate update = new(Sample.Btc, rate, null, new UnixNanos(1L), new UnixNanos(2L));
        await new MarketArchive(_temp.Root).WriteFundingRatesAsync([update]);

        FundingRateUpdate read = Assert.Single(await new MarketArchive(_temp.Root).FundingRatesAsync(Sample.Btc));
        Assert.Equal(update, read);
    }

    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task A_small_funding_rate_is_not_truncated_to_zero()
    {
        FundingRateUpdate update = new(Sample.Btc, 0.0000000000000000004m, null, new UnixNanos(1L), new UnixNanos(2L));
        await new MarketArchive(_temp.Root).WriteFundingRatesAsync([update]);

        FundingRateUpdate read = Assert.Single(await new MarketArchive(_temp.Root).FundingRatesAsync(Sample.Btc));
        Assert.Equal(update.Rate, read.Rate);
    }

    // Control: the same value survives when the column declares a wider scale, which is the shape of the fix.
    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task Control_a_decimal_column_with_a_declared_scale_keeps_the_digits()
    {
        WideRow[] rows = [new WideRow { Rate = 0.0000060681378333333m }];
        using MemoryStream stream = new();
        await ParquetSerializer.SerializeAsync(rows, stream);
        stream.Position = 0;
        IList<WideRow> back = (await ParquetSerializer.DeserializeAsync<WideRow>(stream)).Data;
        Assert.Equal(0.0000060681378333333m, Assert.Single(back).Rate);
    }

    // ----- Backward compatibility: segments written before the column was widened -----

    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task A_segment_written_with_the_old_decimal_38_18_column_still_reads_back()
    {
        FundingRateUpdate[] old =
        [
            new(Sample.Btc, 0.000012345678901234m, new UnixNanos(9L), new UnixNanos(1L), new UnixNanos(2L)),
            new(Sample.Btc, -0.0001m, null, new UnixNanos(3L), new UnixNanos(4L)),
            new(Sample.Btc, 0.01m, new UnixNanos(10L), new UnixNanos(5L), new UnixNanos(6L)),
            new(Sample.Btc, 0m, null, new UnixNanos(7L), new UnixNanos(8L)),
        ];
        await PublishOldSchemaSegmentAsync(old);
        Assert.Equal(18, await FirstSegmentRateScaleAsync());

        MarketArchive archive = new(_temp.Root);
        Assert.Equal(old, await archive.FundingRatesAsync(Sample.Btc));
        Assert.Equal(old, await ToListAsync(archive.StreamFundingRatesAsync(Sample.Btc)));
        Assert.Empty(archive.Check());
    }

    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task Old_and_new_segments_of_one_key_read_back_together_and_consolidate()
    {
        FundingRateUpdate before = new(Sample.Btc, 0.000012345678901234m, null, new UnixNanos(1L), new UnixNanos(2L));
        FundingRateUpdate after = new(Sample.Btc, 0.0000060681378333333m, new UnixNanos(20L), new UnixNanos(3L), new UnixNanos(4L));
        await PublishOldSchemaSegmentAsync([before]);
        MarketArchive archive = new(_temp.Root);
        await archive.WriteFundingRatesAsync([after]);

        Assert.Equal([before, after], await archive.FundingRatesAsync(Sample.Btc));

        // Consolidation reads the old segment and rewrites it in the new schema; nothing is lost or changed.
        Assert.Equal(2, await archive.ConsolidateAsync("funding", Sample.Btc.Value));
        Assert.Single(archive.Segments("funding", Sample.Btc.Value));
        Assert.Equal([before, after], await new MarketArchive(_temp.Root).FundingRatesAsync(Sample.Btc));
    }

    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task The_same_record_in_an_old_and_a_new_segment_consolidates_to_one()
    {
        // Consolidation de-duplicates on the row's JSON, and System.Text.Json writes a decimal's trailing zeros, so
        // this only holds if both schemas hand back the same scale for the same value.
        FundingRateUpdate update = new(Sample.Btc, 0.0001m, null, new UnixNanos(1L), new UnixNanos(2L));
        await PublishOldSchemaSegmentAsync([update]);
        MarketArchive archive = new(_temp.Root);
        await archive.WriteFundingRatesAsync([update]);

        Assert.Equal(1, await archive.ConsolidateAsync("funding", Sample.Btc.Value));
        Assert.Equal([update], await new MarketArchive(_temp.Root).FundingRatesAsync(Sample.Btc));
    }

    [Theory(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    [InlineData("1")]
    [InlineData("-1")]
    [InlineData("7.9")]
    [InlineData("-0.75")]
    [InlineData("9999999999.9999999999999999999")]
    public async Task Rates_at_and_above_one_still_round_trip_in_the_wider_column(string text)
    {
        // DECIMAL(38,28) leaves ten integer digits. No venue publishes a funding rate anywhere near that, but a value
        // whose unscaled form overflows a decimal's 96-bit mantissa must still be written and read correctly.
        decimal rate = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        FundingRateUpdate update = new(Sample.Btc, rate, null, new UnixNanos(1L), new UnixNanos(2L));
        await new MarketArchive(_temp.Root).WriteFundingRatesAsync([update]);

        Assert.Equal(update, Assert.Single(await new MarketArchive(_temp.Root).FundingRatesAsync(Sample.Btc)));
    }

    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task A_new_segment_declares_decimal_38_28_for_the_rate()
    {
        await new MarketArchive(_temp.Root).WriteFundingRatesAsync([new FundingRateUpdate(Sample.Btc, 0.01m, null, new UnixNanos(1L), new UnixNanos(2L))]);
        Assert.Equal(28, await FirstSegmentRateScaleAsync());
    }

    [Fact(Skip = "BUG: #781 - MarketArchive truncates funding rates to 18 decimal places")]
    public async Task A_legacy_funding_file_still_migrates_into_the_wider_column()
    {
        // The migration re-serialises into FundingRow and compares the rows' JSON before committing, so a scale that
        // changed on the way through (trailing zeros included) would be refused rather than imported.
        using TempDirectory source = new();
        LocalObjectStore legacy = new(source.Root);
        LegacyFundingRow[] rows =
        [
            new() { TsEvent = 1, TsInit = 2, Rate = 0.000012345678901234m, NextFundingTime = 9 },
            new() { TsEvent = 3, TsInit = 4, Rate = -0.0001m, NextFundingTime = 0 },
        ];
        await legacy.WriteAsync("funding/BTCUSDT.BINANCE/2-4.parquet", stream => ParquetSerializer.SerializeAsync(rows, stream));

        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(legacy, new LocalObjectStore(_temp.Root)));

        IReadOnlyList<FundingRateUpdate> read = await new MarketArchive(_temp.Root).FundingRatesAsync(Sample.Btc);
        Assert.Equal(rows.Select(r => r.Rate), read.Select(r => r.Rate));
        Assert.Equal(28, await FirstSegmentRateScaleAsync());
    }

    private async Task PublishOldSchemaSegmentAsync(IReadOnlyList<FundingRateUpdate> updates)
    {
        ArchiveJournal journal = new(new LocalObjectStore(_temp.Root));
        string prefix = "funding/" + Bytex.Core.Serialization.ObjectKeyCodec.Encode(Sample.Btc.Value);
        OldFundingRow[] rows = [.. updates.OrderBy(u => u.CreatedTime).Select(u => new OldFundingRow
        {
            EventTime = u.EventTime.Value,
            CreatedTime = u.CreatedTime.Value,
            Rate = u.Rate,
            NextFundingTime = u.NextFundingTime?.Value ?? 0L,
        })];
        ArchiveSegment segment = await journal.StageAsync(prefix, rows[0].CreatedTime, rows[^1].CreatedTime, rows.Length, 0,
            stream => ParquetSerializer.SerializeAsync(rows, stream), CancellationToken.None);
        await journal.PublishAsync(prefix, [segment], [], CancellationToken.None);
    }

    /// <summary>The declared scale of the Rate column in the first funding segment on disk.</summary>
    private async Task<int> FirstSegmentRateScaleAsync()
    {
        string file = Directory.EnumerateFiles(Path.Combine(_temp.Root, "funding"), "*.parquet", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).First();
        await using FileStream stream = File.OpenRead(file);
        await using Parquet.ParquetReader reader = await Parquet.ParquetReader.CreateAsync(stream);
        Parquet.Schema.DecimalDataField field = Assert.IsType<Parquet.Schema.DecimalDataField>(reader.Schema.DataFields.Single(f => f.Name == "Rate"));
        return field.Scale;
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        List<T> list = [];
        await foreach (T item in source)
        {
            list.Add(item);
        }

        return list;
    }

    public sealed class WideRow
    {
        [ParquetDecimal(38, 28)]
        public decimal Rate { get; set; }
    }

    /// <summary>A funding row as the pre-journal archive wrote it, with the old timestamp names.</summary>
    public sealed class LegacyFundingRow
    {
        public long TsEvent { get; set; }

        public long TsInit { get; set; }

        public decimal Rate { get; set; }

        public long NextFundingTime { get; set; }
    }

    /// <summary>FundingRow as it was before the fix: the same columns, with Rate left to Parquet.Net's DECIMAL(38,18).</summary>
    public sealed class OldFundingRow
    {
        public long EventTime { get; set; }

        public long CreatedTime { get; set; }

        public decimal Rate { get; set; }

        public long NextFundingTime { get; set; }
    }
}
