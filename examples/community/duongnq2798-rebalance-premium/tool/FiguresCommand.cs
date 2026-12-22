namespace RebalancePremium.Tool;

/// <summary>For a run outside the study: its rows, in the columns of study.csv.</summary>
public static class FiguresCommand
{
    public static int Run(string work, string runId, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        string report = $"{work}/reports/{runId}/result.json";
        if (!File.Exists(report))
        {
            error.WriteLine($"{report} is missing. Run that backtest first.");
            return 1;
        }

        RunReport run = RunReport.Load(report);
        output.WriteLine("run,window," + Figures.Header);
        foreach (Window window in Window.All().Take(2).Where(w => run.Equity[^1].Time >= Figures.Midnight(w.To)))
        {
            output.WriteLine($"{runId},{window.Name},{Figures.Of(run, window).ToCsv()}");
        }

        return 0;
    }
}
