using System.CommandLine;
using ExitPilot.Tools;

RootCommand root = new("Command-line tools of ExitPilot. Run them from the root of the Bytex repository.")
{
    Downloads.Command(),
    Catalogs.Command(),
    Chain.Command(),
    Configs.Command(),
    Sample.Command(),
    Planner.Command(),
    Guide.Command(),
    Check.Command(),
    Study.Command(),
    PayoutDays.Command(),
    PlainShort.Command(),
    Promises.Command(),
    Forecast.Command(),
    WorstFunding.Command(),
    Charts.Command(),
};
try
{
    return await root.Parse(args).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
}
catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or FormatException or HttpRequestException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
