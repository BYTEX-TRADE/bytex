using FixedForFloating.Tool;

const string Entry = "examples/community/duongnq2798-fixed-for-floating";
const string Work = "data/fixed-for-floating";

string? Option(string name, string? fallback)
{
    int at = Array.IndexOf(args, name);
    return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
}

try
{
    switch (args.FirstOrDefault())
    {
        case "prepare":
            // --until 2024-12 leaves the holdout out of the catalog altogether.
            return await Archive.PrepareAsync($"{Entry}/data.sha256", $"{Work}/archive", $"{Work}/catalog", Option("--until", null), Console.Out);

        case "verify" when args.Contains("--offline"):
            // Only the two committed files: no download, no catalog, no fresh run.
            return await Accounts.VerifyAsync(Option("--committed", $"{Entry}/result.json")!, $"{Entry}/backtest.json", Console.Out);

        case "verify":
            return await Audit.VerifyAsync(Entry, Option("--fresh", $"{Work}/reports/fixed-for-floating/result.json")!, Option("--committed", $"{Entry}/result.json")!, $"{Work}/catalog", Console.Out);

        case "study":
            return await Study.RunAsync($"{Entry}/backtest.json", Option("--window", "development")!);

        default:
            Console.Error.WriteLine("Usage, from the repository root: prepare [--until yyyy-MM] | verify [--offline] [--fresh file] [--committed file] | study [--window development|holdout]");
            return 2;
    }
}
catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException)
{
    // A missing file, a changed checksum or no connection. Anything else is a bug and keeps its stack trace.
    Console.Error.WriteLine($"{e.Message}\nRun this from the repository root, with the commands of the README in order.");
    return 1;
}
