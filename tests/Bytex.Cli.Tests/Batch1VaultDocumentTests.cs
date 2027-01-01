using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Data;
using Bytex.Documents;

namespace Bytex.Cli.Tests;

public sealed class Batch1VaultDocumentTests
{
    [Theory]
    [InlineData("run")]
    [InlineData("inline")]
    [InlineData("sweep")]
    [InlineData("emptyRun")]
    public async Task Issue4404_Vault_admission_requires_inline_documents_before_processing_the_grant(string shape)
    {
        // This deliberately unusable grant has no endpoint or credentials.
        var grant = new VaultArchiveGrant("", "", "", "", "", "", "", DateTimeOffset.UnixEpoch);
        var inline = JsonSerializer.SerializeToElement(new { document = new { } });
        var path = JsonSerializer.SerializeToElement(new { documentPath = "fixture.json" });
        var run = new BacktestRunConfig
        {
            Venues = [],
            Data = [],
            Strategies = [new StrategyDefinition(DocumentStrategyProvider.ProviderId, "sample", shape == "run" ? path : inline)],
        };
        var batch = new BacktestBatchConfig
        {
            Run = shape == "emptyRun" ? null! : run,
            Sweeps = shape == "sweep" ? [new BacktestSweep { Path = "documentPath", Values = ["fixture.json"] }] : [],
        };
        bool single = shape is "run" or "inline";
        var payload = JsonSerializer.SerializeToNode(
            new { version = 2, grant, run = single ? run : null, batch = single ? null : batch }, BytexJson.Options)!;
        if (shape == "emptyRun")
        {
            payload["batch"]!["run"] = null;
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        using var request = new MemoryStream(bytes);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => VaultHistoricalCommand.ExecuteAsync(request, default));
        Assert.Contains(shape == "inline" ? "grant" : "self-contained", failure.Message, StringComparison.OrdinalIgnoreCase);
    }
}
