using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>Picks from any list of validators the one that should be paid first.</summary>
internal static class Planner
{
    private const long Day = 86_400;
    private const int Shown = 5;

    public static Command Command()
    {
        Option<string> validators = new("--validators") { Description = "Numbers of the validators, separated by commas", Required = true };
        Option<string> now = new("--now") { Description = "Moment of the decision, for example 2025-10-27T18:33:11Z", Required = true };
        Option<string> unlock = new("--unlock") { Description = "Moment at which the ETH unlocks when the exit is asked for now", Required = true };
        Option<string> line = new("--line") { Description = "Readings of the payout line", DefaultValueFactory = _ => Options.List("payout-line.csv") };
        Command command = new("pick", "Pick from a list of validators the one that should be paid first.") { validators, now, unlock, line };
        command.SetAction(parse =>
        {
            long moment = Configs.Seconds(parse.GetValue(now)!);
            long free = Configs.Seconds(parse.GetValue(unlock)!);
            PayoutLine payouts = new(Lists.ReadLine(parse.GetValue(line)!), moment);
            List<(int Validator, long Unlock)> own = [.. parse.GetValue(validators)!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(v => (Lists.Int(v), free))];
            Pick best = payouts.Choose(own);
            Console.WriteLine($"Take out validator {best.Validator}. Its payout is expected on {Lists.Utc(best.Expected)} UTC, give or take {PayoutLine.Margin(moment, free)} day(s).");
            foreach ((int validator, long expected) in own.Where(v => v.Validator != best.Validator)
                .Select(v => (v.Validator, payouts.Expected(v.Validator, free + PayoutLine.Reserve))).OrderBy(v => v.Item2).Take(Shown))
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {validator}: {Lists.Utc(expected)}, {(decimal)(expected - best.Expected) / Day:0.0} days later"));
            }
        });
        return command;
    }
}
