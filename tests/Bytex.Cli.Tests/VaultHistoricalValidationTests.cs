using System.Text;
using System.Text.Json;

namespace Bytex.Cli.Tests;

public sealed class VaultHistoricalValidationTests
{
    private static object ExpiredGrant() => new
    {
        origin = "https://127.0.0.1:1",
        certificateSha256 = new string('0', 64),
        bearer = "token",
        pin = "pin-1",
        expectedRevision = new string('0', 64),
        sourceDigest = new string('0', 64),
        generation = "gen-1",
        expiresAt = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
    };

    private static MemoryStream StreamOf(object request) =>
        new(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request)));

    [Fact]
    public async Task Run_payload_with_documentPath_is_refused_before_vault_access()
    {
        using MemoryStream input = StreamOf(new
        {
            version = 2,
            grant = ExpiredGrant(),
            run = new
            {
                venues = Array.Empty<object>(),
                data = Array.Empty<object>(),
                strategies = new[]
                {
                    new
                    {
                        providerId = "bytex.document",
                        name = "doc",
                        payload = new { documentPath = "secret.json" },
                    },
                },
            },
        });

        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultHistoricalCommand.ExecuteAsync(input, CancellationToken.None));

        Assert.Equal("Expected one self-contained historical document.", ex.Message);
    }

    [Fact]
    public async Task Batch_targeting_documentPath_via_sweep_or_parameter_set_is_refused_before_vault_access()
    {
        object inlineRun = new
        {
            venues = Array.Empty<object>(),
            data = Array.Empty<object>(),
            strategies = new[]
            {
                new
                {
                    providerId = "bytex.document",
                    name = "doc",
                    payload = new { document = new { } },
                },
            },
        };

        using MemoryStream sweepInput = StreamOf(new
        {
            version = 2,
            grant = ExpiredGrant(),
            batch = new
            {
                run = inlineRun,
                sweeps = new[] { new { path = "documentPath", values = new[] { "secret.json" } } },
            },
        });

        InvalidDataException sweepEx = await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultHistoricalCommand.ExecuteAsync(sweepInput, CancellationToken.None));
        Assert.Equal("Expected one self-contained historical document.", sweepEx.Message);

        using MemoryStream paramSetInput = StreamOf(new
        {
            version = 2,
            grant = ExpiredGrant(),
            batch = new
            {
                run = inlineRun,
                parameterSets = new[] { new { values = new Dictionary<string, string> { ["DocumentPath"] = "secret.json" } } },
            },
        });

        InvalidDataException paramEx = await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultHistoricalCommand.ExecuteAsync(paramSetInput, CancellationToken.None));
        Assert.Equal("Expected one self-contained historical document.", paramEx.Message);
    }

    [Fact]
    public async Task Batch_with_null_run_throws_InvalidDataException_not_NullReferenceException()
    {
        using MemoryStream input = StreamOf(new
        {
            version = 2,
            grant = ExpiredGrant(),
            batch = new { run = (object?)null },
        });

        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultHistoricalCommand.ExecuteAsync(input, CancellationToken.None));

        Assert.Equal("Expected one self-contained historical document.", ex.Message);
    }
}
