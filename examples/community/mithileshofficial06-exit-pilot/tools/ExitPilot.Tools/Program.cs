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
    Promises.Command(),
    WorstFunding.Command(),
    Charts.Command(),
};
return await root.Parse(args).InvokeAsync();
