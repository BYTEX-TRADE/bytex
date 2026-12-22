using System.Globalization;
using RebalancePremium.Tool;

const string Entry = "examples/community/duongnq2798-rebalance-premium";
const string Work = "data/rebalance-premium";

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (!Directory.Exists(Entry))
{
    Console.Error.WriteLine($"{Entry} not found. Run from the repository root.");
    return 2;
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    return await RunAsync().ConfigureAwait(false);
}
catch (HttpRequestException e)
{
    Console.Error.WriteLine($"Download failed: {e.Message} Run the command again; finished files are kept.");
    return 1;
}

async Task<int> RunAsync()
{
    switch (args)
    {
        case ["prepare"]:
            if (!await Archive.PrepareAsync($"{Entry}/dataset.csv", Work, stop.Token).ConfigureAwait(false))
            {
                return 1;
            }

            Study.Write($"{Entry}/backtest.json", $"{Work}/study");
            Console.WriteLine($"Wrote {Work}/catalog and the study configurations in {Work}/study");
            return 0;
        case ["verify"]:
            return await new Verify(Entry, Work).RunAsync(stop.Token).ConfigureAwait(false);
        case ["figures", string runId]:
            return FiguresCommand.Run(Work, runId, Console.Out, Console.Error);
        case ["universe"]:
            return await Universe.CheckAsync($"{Entry}/backtest.json", $"{Work}/universe", stop.Token).ConfigureAwait(false);
        default:
            Console.Error.WriteLine("Commands: prepare | verify | figures <run-id> | universe");
            return 2;
    }
}
