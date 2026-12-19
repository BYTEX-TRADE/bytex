using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

// Why: a run that loads its data whole opened one catalog per path, but kept them in a dictionary that ignored case.
// On a file system that tells "Catalog" from "catalog" - Linux, a case-sensitive macOS volume, an S3 prefix - those
// are two catalogs, and the second data set was read from the first: empty, or somebody else's data, with nothing
// said. A chunked run of the same configuration opens each path as written, so the two paths of a run also disagreed.
public sealed class CatalogPathCaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bytex-catalog-case-tests-" + Guid.NewGuid().ToString("N"));
    private readonly CurrencyPair _spot = TestInstruments.Spot();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private QuoteTick Quote(long nanos)
    {
        UnixNanos t = new(nanos);
        return new QuoteTick(_spot.Id, new Price(100m, 2), new Price(101m, 2), new Quantity(1m, 3), new Quantity(1m, 3), t, t);
    }

    private BacktestDataConfig QuotesFrom(string catalogPath) => new()
    {
        CatalogPath = catalogPath,
        DataKind = "quotes",
        MarketKey = _spot.Id,
    };

    [CaseSensitiveFileSystemFact]
    public async Task Catalog_paths_that_differ_only_in_case_are_two_catalogs()
    {
        string upper = Path.Combine(_root, "Catalog");
        string lower = Path.Combine(_root, "catalog");

        MarketArchive first = new(upper);
        await first.WriteInstrumentsAsync([_spot]);
        await first.WriteQuoteTicksAsync([Quote(1_700_000_000_000_000_000L)]);

        MarketArchive second = new(lower);
        await second.WriteInstrumentsAsync([_spot]);
        await second.WriteQuoteTicksAsync([Quote(1_700_000_000_000_000_001L), Quote(1_700_000_000_000_000_002L)]);

        BacktestRunConfig run = new()
        {
            Engine = new BacktestEngineConfig { RunId = "catalog-case" },
            Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["10000 USDT"] }],
            Data = [QuotesFrom(upper), QuotesFrom(lower)],
        };

        using BacktestEngine engine = await new BacktestNode().BuildEngineAsync(run);

        // One quote from the first catalog and two from the second: each path is read for what it holds.
        Assert.Equal(
            [1_700_000_000_000_000_000L, 1_700_000_000_000_000_001L, 1_700_000_000_000_000_002L],
            engine.Data.OfType<QuoteTick>().Select(q => q.EventTime.Value).Order().ToArray());
    }
}

/// <summary>
/// A fact about two paths that differ only in case, which only exist as two directories where the file system tells
/// them apart. Elsewhere - Windows, a default macOS volume - they are one directory and the question does not arise,
/// so the test is SKIPPED there with the reason rather than passing for having checked nothing.
/// </summary>
internal sealed class CaseSensitiveFileSystemFactAttribute : FactAttribute
{
    public CaseSensitiveFileSystemFactAttribute()
    {
        if (!TempIsCaseSensitive())
        {
            Skip = "The temporary directory's file system does not tell paths apart by case.";
        }
    }

    private static bool TempIsCaseSensitive()
    {
        string probe = Path.Combine(Path.GetTempPath(), "bytex-case-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(probe);
        try
        {
            return !Directory.Exists(Path.Combine(Path.GetDirectoryName(probe)!, Path.GetFileName(probe).ToUpperInvariant()));
        }
        finally
        {
            Directory.Delete(probe);
        }
    }
}
