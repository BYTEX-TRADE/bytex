using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data.Tests.Support;
using Xunit;

namespace Bytex.Data.Tests;

public sealed class CsvBarLoaderExtraTests : IDisposable
{
    private const long Jan1 = 1_704_067_200_000_000_000L;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Duplicate_timestamp_with_conflicting_ohlc_is_rejected()
    {
        // Two rows for the same timestamp with different closes - the loader must refuse
        // instead of silently keeping one.
        string path = _temp.WriteLines(
            "bars.csv",
            "timestamp,open,high,low,close,volume",
            "2024-01-01T00:00:00Z,42000.10,42010.55,41990.00,42005.25,12.5",
            "2024-01-01T00:00:00Z,42000.10,42010.55,41990.00,42010.00,12.5");

        FormatException error = Assert.Throws<FormatException>(() =>
            CsvLoader.LoadBars(path, TestInstruments.BtcUsdt(), Sample.BtcMinute));

        Assert.Contains("Duplicate timestamp", error.Message);
        Assert.Contains("conflicting OHLC", error.Message);
    }

    [Fact]
    public void Duplicate_timestamp_with_same_ohlc_is_allowed()
    {
        // Identical rows are harmless duplicates; only conflicting OHLC is rejected.
        string path = _temp.WriteLines(
            "bars.csv",
            "timestamp,open,high,low,close,volume",
            "2024-01-01T00:00:00Z,42000.10,42010.55,41990.00,42005.25,12.5",
            "2024-01-01T00:00:00Z,42000.10,42010.55,41990.00,42005.25,12.5");

        IReadOnlyList<Bar> bars = CsvLoader.LoadBars(path, TestInstruments.BtcUsdt(), Sample.BtcMinute);
        Assert.Equal(2, bars.Count);
    }
}
