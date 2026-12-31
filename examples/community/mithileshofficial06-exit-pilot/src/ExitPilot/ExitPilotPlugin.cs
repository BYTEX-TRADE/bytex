using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;

namespace ExitPilot;

/// <summary>
/// Makes the strategy visible to Bytex and supplies the two behaviours of the simulated accounts:
/// the payout lock and the transfer desk. A backtest names them in the "modules" of an account.
/// </summary>
public sealed class ExitPilotPlugin : IPlugin, ISimulationModuleFactory
{
    public string Id => "exitpilot";

    public string Version => "1.0.0";

    public IReadOnlyList<string> Names => [PayoutLock.ModuleName, TransferDesk.ModuleName];

    /// <summary>Nothing to register: Bytex finds the strategy by its type name and the behaviours through this class.</summary>
    public void Register(IPluginRegistry registry)
    {
    }

    public ISimulationModule Create(string name, IReadOnlyDictionary<string, string> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        string desk = parameters.GetValueOrDefault("desk", "main");
        if (string.Equals(name, PayoutLock.ModuleName, StringComparison.OrdinalIgnoreCase))
        {
            return new PayoutLock(desk, Lists.ReadPayments(Required(name, parameters, "payments")));
        }

        if (!string.Equals(name, TransferDesk.ModuleName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"'{name}' is not a behaviour of ExitPilot. It has {string.Join(" and ", Names)}.");
        }

        if (parameters.TryGetValue("hours", out string? hours))
        {
            Desk opened = Desk.Open(desk);
            opened.TransferTime = TimeSpan.FromHours(double.Parse(hours, CultureInfo.InvariantCulture));
            opened.TransferFee = Lists.Number(Required(name, parameters, "fee"));
        }

        if (parameters.TryGetValue("fails", out string? fails))
        {
            Failure kind = Enum.Parse<Failure>(parameters.GetValueOrDefault("failure", nameof(Failure.NoAnswer)), ignoreCase: true);
            Desk.Join(desk).PlanFailure(Required(name, parameters, "account"), kind, UnixNanos.Parse(fails));
        }

        return new TransferDesk(desk);
    }

    private static string Required(string name, IReadOnlyDictionary<string, string> parameters, string key) =>
        parameters.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"The behaviour {name} needs '{key}'.");
}
