using Bytex.Data;

namespace Bytex.Backtest;

/// <summary>Verified archive identity and independent per-run semantic and configuration hashes.</summary>
public sealed record VaultHistoricalReceipt(string ArchiveRevision, string TransportPin, string SourceDigest,
    string Generation, IReadOnlyList<HistoricalRunResult> Runs);

public sealed partial class BacktestNode
{
    internal Func<VaultArchiveStore, CancellationToken, Task>? VaultMetadata { get; set; }
    internal Action<Bytex.Core.Model.Data.Bar>? PrimaryDispatch { get; set; }
    internal Func<Bytex.Core.Model.Data.CandleSeries?>? PrimarySeries { get; set; }

    /// <summary>
    /// Execute against one explicitly authorized generation. Each stream must specify the exact
    /// vault://{pin} and the independently expected native revision. No other catalog is opened.
    /// </summary>
    public Task<VaultHistoricalReceipt> RunVaultHistoricalAsync(BacktestRunConfig run, VaultArchiveGrant grant,
        CancellationToken ct = default) => RunVaultHistoricalCoreAsync([run], grant, ct);

    /// <summary>All points share the same admission and either qualify together or return no result.</summary>
    public Task<VaultHistoricalReceipt> RunVaultHistoricalBatchAsync(BacktestBatchConfig batch, VaultArchiveGrant grant,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return RunVaultHistoricalCoreAsync(BacktestBatchPlanner.Expand(batch).Select(p => p.Run), grant, ct);
    }

    private async Task<VaultHistoricalReceipt> RunVaultHistoricalCoreAsync(IEnumerable<BacktestRunConfig> plan,
        VaultArchiveGrant grant, CancellationToken ct)
    {
        using var session = await VaultArchiveStore.OpenAsync(grant, ct).ConfigureAwait(false);
        var lifetime = session.Lifetime;
        if (VaultMetadata != null) { await VaultMetadata(session, lifetime).ConfigureAwait(false); }
        var results = new List<HistoricalRunResult>();
        foreach (var run in plan)
        {
            lifetime.ThrowIfCancellationRequested();
            results.Add(await RunHistoricalCoreAsync(run, session, lifetime).ConfigureAwait(false));
        }
        if (results.Count == 0) { throw new InvalidOperationException("The historical plan was empty."); }

        // A lease can expire, be withdrawn or lose its host while the engine is processing
        // previously verified blocks. Check admission again before returning any result.
        await session.RevalidateAsync(ct).ConfigureAwait(false);
        lifetime.ThrowIfCancellationRequested();
        return new(session.ExpectedRevision, session.Pin, session.SourceDigest, session.Generation, results.AsReadOnly());
    }
}
